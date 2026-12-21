// Ported from TypeScript v7.1.2: tsc/internal/diagnosticwriter/diagnosticwriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go io.Writer -> System.IO.TextWriter. fmt verbs are written out explicitly (no culture is ever involved): integers
// go through stack-formatted spans, `%*d` / `%*s` through explicit left padding, and strings.Repeat through
// WriteRepeated (which keeps Go's panic on a negative count).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.Scanning;
using TsSharp.TsPath;

namespace TsSharp.DiagnosticWriter;

/// <summary>Go: <c>type FileLike interface</c>. <see cref="SourceFile"/> implements it (see SourceFile.FileLike.cs).</summary>
public interface FileLike : SourceFileLike
{
    RootedFilePath FileName();
}

/// <summary>Diagnostic interface abstracts over ast.Diagnostic and LSP diagnostics.</summary>
// DIVERGENCE: Go names this interface `Diagnostic`; it is `IDiagnostic` here so that it does not clash with
// TsSharp.Ast.Diagnostic in files that import both namespaces. Naming only; the members are Go's.
public interface IDiagnostic
{
    FileLike? File();
    int Pos();
    int End();
    int Len();
    int Code();
    Category Category();

    /// <summary>
    /// Source is a custom prefix shown before the code instead of "TS" (empty means "TS"). A non-empty value marks the
    /// diagnostic as coming from an external source (e.g. a content mapper).
    /// </summary>
    string Source();

    string Localize(Locale locale);

    /// <summary>Go returns a slice that may be nil.</summary>
    IDiagnostic[]? MessageChain();

    /// <summary>Go returns a slice that may be nil.</summary>
    IDiagnostic[]? RelatedInformation();
}

/// <summary>ASTDiagnostic wraps ast.Diagnostic to implement the Diagnostic interface.</summary>
public sealed class ASTDiagnostic : IDiagnostic
{
    public ASTDiagnostic(Diagnostic diagnostic)
    {
        Diagnostic = diagnostic;
    }

    /// <summary>Go: the embedded <c>*ast.Diagnostic</c>.</summary>
    public Diagnostic Diagnostic { get; }

    public IDiagnostic[] RelatedInformation()
    {
        List<Diagnostic>? related = Diagnostic.RelatedInformation();
        int count = related == null ? 0 : related.Count;
        var result = new IDiagnostic[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = new ASTDiagnostic(related![i]);
        }
        return result;
    }

    public FileLike? File()
    {
        SourceFile? file = Diagnostic.File();
        if (file == null)
        {
            return null;
        }
        RootedFilePath fileName = file.FileName();
        SourceFile? canonical = file.CanonicalSourceFile();
        if (canonical != null)
        {
            fileName = canonical.FileName();
        }
        if (Resolve().useOriginal)
        {
            // The mapper's own diagnostics (Source != "") already carry original ranges; compiler
            // diagnostics have their transformed ranges mapped back. Both render against the original,
            // untransformed text. Diagnostics in synthesized code (see resolve) keep the virtual text.
            return OriginalTextFile.NewOriginalTextFile(file, fileName);
        }
        if (fileName != file.FileName())
        {
            return new RenamedFile(file, fileName);
        }
        return file;
    }

    public string Source() => Diagnostic.Source();

    public int Pos() => Resolve().loc.Pos;

    public int End() => Resolve().loc.End;

    public int Len() => Resolve().loc.Len;

    // Go: promoted from the embedded *ast.Diagnostic.
    public int Code() => Diagnostic.Code();

    // Go: promoted from the embedded *ast.Diagnostic.
    public Category Category() => Diagnostic.Category();

    // Go: promoted from the embedded *ast.Diagnostic.
    public string Localize(Locale locale) => Diagnostic.Localize(locale);

    /// <summary>
    /// resolve determines where and against which text a diagnostic should be reported. A content mapper's own
    /// diagnostics already carry original ranges. A compiler diagnostic on a content-mapped file has its virtual range
    /// mapped back to the original; if it falls entirely within synthesized code, there is no original location, so it
    /// is shown against the virtual text and flagged as synthesized.
    /// </summary>
    internal ResolvedLocation Resolve()
    {
        TextRange loc = Diagnostic.Loc();
        SourceFile? file = Diagnostic.File();
        if (file == null)
        {
            return new ResolvedLocation(loc, false, false);
        }
        if (Diagnostic.Source() != "")
        {
            return new ResolvedLocation(loc, true, false);
        }
        if (file.SpanMap() != null)
        {
            // Go:
            //   mapped, fidelity := file.SpanMap().VirtualToOriginalSpan(loc)
            //   if fidelity == spanmap.FidelityNone { return resolvedLocation{loc: loc, synthesized: true} }
            //   return resolvedLocation{loc: mapped, useOriginal: true}
            throw new NotImplementedException("port: diagnosticwriter/diagnosticwriter.go:resolve (needs spanmap/spanmap.go:VirtualToOriginalSpan)");
        }
        return new ResolvedLocation(loc, false, false);
    }

    public IDiagnostic[] MessageChain()
    {
        List<Diagnostic>? chain = Diagnostic.MessageChain();
        int count = chain == null ? 0 : chain.Count;
        // Go appends to a slice with capacity len(chain)+1; resolve() is pure, so it is evaluated up front to size
        // the array exactly.
        bool synthesized = Resolve().synthesized;
        var result = new IDiagnostic[count + (synthesized ? 1 : 0)];
        for (int i = 0; i < count; i++)
        {
            result[i] = new ASTDiagnostic(chain![i]);
        }
        if (synthesized)
        {
            // The diagnostic points into synthesized virtual code; make clear the shown location is not in the
            // original file, and which content mapper produced it.
            Diagnostic note = AstUtil.NewCompilerDiagnostic(
                Diagnostics.This_location_is_in_virtual_code_produced_by_the_content_mapper_0_and_has_no_corresponding_location_in_the_original_file,
                Diagnostic.File().ContentMapper());
            result[count] = DiagnosticWriterUtil.WrapASTDiagnostic(note);
        }
        return result;
    }
}

/// <summary>Go: <c>resolvedLocation</c> describes how a diagnostic on a content-mapped file should be reported.</summary>
internal readonly struct ResolvedLocation(TextRange loc, bool useOriginal, bool synthesized)
{
    internal readonly TextRange loc = loc;
    internal readonly bool useOriginal = useOriginal; // render against the file's original, untransformed text
    internal readonly bool synthesized = synthesized; // the range is in virtual code with no corresponding original location
}

/// <summary>
/// Go: <c>originalTextFile</c> presents a source file's original (untransformed) text as a FileLike, so that
/// diagnostics whose ranges point into that text render at the correct locations.
/// </summary>
internal sealed class OriginalTextFile : FileLike
{
    private readonly RootedFilePath fileName;
    private readonly string text;
    private readonly int[] lineMap;

    private OriginalTextFile(RootedFilePath fileName, string text, int[] lineMap)
    {
        this.fileName = fileName;
        this.text = text;
        this.lineMap = lineMap;
    }

    internal static OriginalTextFile NewOriginalTextFile(SourceFile file, RootedFilePath fileName)
    {
        string text = file.OriginalText();
        return new OriginalTextFile(fileName, text, CoreUtil.ComputeECMALineStarts(text));
    }

    public RootedFilePath FileName() => fileName;

    public string Text() => text;

    public int[] ECMALineMap() => lineMap;
}

/// <summary>Go: <c>renamedFile</c>.</summary>
internal sealed class RenamedFile(SourceFile file, RootedFilePath fileName) : FileLike
{
    public RootedFilePath FileName() => fileName;

    public string Text() => file.Text();

    public int[] ECMALineMap() => file.ECMALineMap();
}

/// <summary>Go: <c>type FormattingOptions struct</c>.</summary>
public sealed class FormattingOptions
{
    public Locale Locale;

    /// <summary>Go: the embedded <c>tspath.CaseSensitivity</c>.</summary>
    public CaseSensitivity CaseSensitivity;

    public RootedDirectoryPath CurrentDirectory;
    public string NewLine = "";
}

/// <summary>Go: <c>type FormattedWriter func(output io.Writer, text string, formatStyle string)</c>.</summary>
public delegate void FormattedWriter(TextWriter output, string text, string formatStyle);

/// <summary>Go: <c>type ErrorSummary struct</c>.</summary>
public sealed class ErrorSummary
{
    public int TotalErrorCount;
    public List<IDiagnostic>? GlobalErrors;

    /// <summary>Go: <c>map[FileLike][]Diagnostic</c> keyed by interface identity, hence a reference-equality dictionary.</summary>
    public Dictionary<FileLike, List<IDiagnostic>>? ErrorsByFile;

    public FileLike[] SortedFiles = [];
}

public static partial class DiagnosticWriterUtil
{
    internal static string FormatFileNameRelativeTo(RootedFilePath fileName, RootedDirectoryPath directory, CaseSensitivity caseSensitivity)
    {
        (RelativePath relativePath, bool ok) = caseSensitivity.RelativePathFromDirectory(directory, fileName);
        if (ok)
        {
            return relativePath.AsString();
        }
        return fileName.AsString();
    }

    public static ASTDiagnostic WrapASTDiagnostic(Diagnostic d) => new(d);

    public static ASTDiagnostic[] WrapASTDiagnostics(ReadOnlySpan<Diagnostic> diags)
    {
        var result = new ASTDiagnostic[diags.Length];
        for (int i = 0; i < diags.Length; i++)
        {
            result[i] = WrapASTDiagnostic(diags[i]);
        }
        return result;
    }

    public static IDiagnostic[] FromASTDiagnostics(ReadOnlySpan<Diagnostic> diags)
    {
        var result = new IDiagnostic[diags.Length];
        for (int i = 0; i < diags.Length; i++)
        {
            result[i] = WrapASTDiagnostic(diags[i]);
        }
        return result;
    }

    public static IDiagnostic[] ToDiagnostics<T>(ReadOnlySpan<T> diags) where T : IDiagnostic
    {
        var result = new IDiagnostic[diags.Length];
        for (int i = 0; i < diags.Length; i++)
        {
            result[i] = diags[i];
        }
        return result;
    }

    public static int CompareASTDiagnostics(ASTDiagnostic a, ASTDiagnostic b) => AstUtil.CompareDiagnostics(a.Diagnostic, b.Diagnostic);

    internal const string ForegroundColorEscapeGrey = "\u001b[90m";
    internal const string ForegroundColorEscapeRed = "\u001b[91m";
    internal const string ForegroundColorEscapeYellow = "\u001b[93m";
    internal const string ForegroundColorEscapeBlue = "\u001b[94m";
    internal const string ForegroundColorEscapeCyan = "\u001b[96m";

    internal const string GutterStyleSequence = "\u001b[7m";
    internal const string GutterSeparator = " ";
    internal const string ResetEscapeSequence = "\u001b[0m";
    internal const string Ellipsis = "...";

    public static void FormatDiagnosticsWithColorAndContext(TextWriter output, ReadOnlySpan<IDiagnostic> diags, FormattingOptions formatOpts)
    {
        if (diags.Length == 0)
        {
            return;
        }
        for (int i = 0; i < diags.Length; i++)
        {
            if (i > 0)
            {
                output.Write(formatOpts.NewLine);
            }
            FormatDiagnosticWithColorAndContext(output, diags[i], formatOpts);
        }
    }

    public static void FormatDiagnosticWithColorAndContext(TextWriter output, IDiagnostic diagnostic, FormattingOptions formatOpts)
    {
        if (diagnostic.File() != null)
        {
            FileLike file = diagnostic.File()!;
            int pos = diagnostic.Pos();
            WriteLocation(output, file, pos, formatOpts, WriteWithStyleAndReset);
            output.Write(" - ");
        }

        WriteWithStyleAndReset(output, diagnostic.Category().Name(), GetCategoryFormat(diagnostic.Category()));
        // Go: fmt.Fprintf(output, "%s %s%d: %s", foregroundColorEscapeGrey, diagnosticPrefix(diagnostic), diagnostic.Code(), resetEscapeSequence)
        output.Write(ForegroundColorEscapeGrey);
        output.Write(' ');
        output.Write(DiagnosticPrefix(diagnostic));
        WriteInt(output, diagnostic.Code());
        output.Write(": ");
        output.Write(ResetEscapeSequence);
        WriteFlattenedDiagnosticMessage(output, diagnostic, formatOpts.NewLine, formatOpts.Locale);

        if (diagnostic.File() != null && diagnostic.Code() != Diagnostics.File_appears_to_be_binary.Code())
        {
            output.Write(formatOpts.NewLine);
            WriteCodeSnippet(output, diagnostic.File()!, diagnostic.Pos(), diagnostic.Len(), GetCategoryFormat(diagnostic.Category()), "", formatOpts);
            output.Write(formatOpts.NewLine);
        }

        // Go calls RelatedInformation() three times; it has no side effects, so it is called once.
        IDiagnostic[]? relatedInformations = diagnostic.RelatedInformation();
        if (relatedInformations != null && relatedInformations.Length > 0)
        {
            foreach (IDiagnostic relatedInformation in relatedInformations)
            {
                FileLike? file = relatedInformation.File();
                if (file != null)
                {
                    output.Write(formatOpts.NewLine);
                    output.Write("  ");
                    int pos = relatedInformation.Pos();
                    WriteLocation(output, file, pos, formatOpts, WriteWithStyleAndReset);
                    output.Write(" - ");
                    WriteFlattenedDiagnosticMessage(output, relatedInformation, formatOpts.NewLine, formatOpts.Locale);
                    WriteCodeSnippet(output, file, pos, relatedInformation.Len(), ForegroundColorEscapeCyan, "    ", formatOpts);
                }
                output.Write(formatOpts.NewLine);
            }
        }
    }

    internal static void WriteCodeSnippet(TextWriter writer, FileLike sourceFile, int start, int length, string squiggleColor, string indent, FormattingOptions formatOpts)
    {
        (int firstLine, int firstLineChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(sourceFile, start);
        (int lastLine, int lastLineChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(sourceFile, start + length);
        if (length == 0)
        {
            lastLineChar++; // When length is zero, squiggle the character right after the start position.
        }

        string text = sourceFile.Text();
        int lastLineOfFile = ScannerUtil.GetECMALineOfPosition(sourceFile, text.Length);

        bool hasMoreThanFiveLines = lastLine - firstLine >= 4;
        int gutterWidth = DecimalLength(lastLine + 1);
        if (hasMoreThanFiveLines)
        {
            gutterWidth = Math.Max(Ellipsis.Length, gutterWidth);
        }

        for (int i = firstLine; i <= lastLine; i++)
        {
            writer.Write(formatOpts.NewLine);

            // If the error spans over 5 lines, we'll only show the first 2 and last 2 lines,
            // so we'll skip ahead to the second-to-last line.
            if (hasMoreThanFiveLines && firstLine + 1 < i && i < lastLine - 1)
            {
                writer.Write(indent);
                writer.Write(GutterStyleSequence);
                WritePadded(writer, Ellipsis, gutterWidth);
                writer.Write(ResetEscapeSequence);
                writer.Write(GutterSeparator);
                writer.Write(formatOpts.NewLine);
                i = lastLine - 1;
            }

            int lineStart = ScannerUtil.GetECMAPositionOfLineAndByteOffset(sourceFile, i, 0);
            int lineEnd;
            if (i < lastLineOfFile)
            {
                lineEnd = ScannerUtil.GetECMAPositionOfLineAndByteOffset(sourceFile, i + 1, 0);
            }
            else
            {
                lineEnd = text.Length;
            }

            ReadOnlySpan<char> lineContent = TrimRightGoSpace(text.AsSpan(lineStart, lineEnd - lineStart)); // trim from end
            // Tabs are converted to single spaces while writing (see WriteReplacingTabs); the length is unchanged.

            // Output the gutter and the actual contents of the line.
            writer.Write(indent);
            writer.Write(GutterStyleSequence);
            WritePaddedInt(writer, i + 1, gutterWidth);
            writer.Write(ResetEscapeSequence);
            writer.Write(GutterSeparator);
            WriteReplacingTabs(writer, lineContent);
            writer.Write(formatOpts.NewLine);

            // Output the gutter and the error span for the line using tildes.
            writer.Write(indent);
            writer.Write(GutterStyleSequence);
            WritePadded(writer, "", gutterWidth);
            writer.Write(ResetEscapeSequence);
            writer.Write(GutterSeparator);
            writer.Write(squiggleColor);
            if (i == firstLine)
            {
                // If we're on the last line, then limit it to the last character of the last line.
                // Otherwise, we'll just squiggle the rest of the line, giving 'slice' no end position.
                int lastCharForLine;
                if (i == lastLine)
                {
                    lastCharForLine = lastLineChar;
                }
                else
                {
                    lastCharForLine = lineContent.Length; // Go: core.UTF16Len(lineContent)
                }

                // Fill with spaces until the first character,
                // then squiggle the remainder of the line.
                WriteRepeated(writer, ' ', firstLineChar);
                WriteRepeated(writer, '~', lastCharForLine - firstLineChar);
            }
            else if (i == lastLine)
            {
                // Squiggle until the final character.
                WriteRepeated(writer, '~', lastLineChar);
            }
            else
            {
                // Squiggle the entire line.
                WriteRepeated(writer, '~', lineContent.Length); // Go: core.UTF16Len(lineContent)
            }

            writer.Write(ResetEscapeSequence);
        }
    }

    public static string FlattenDiagnosticMessage(IDiagnostic d, string newLine, Locale locale)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        WriteFlattenedDiagnosticMessage(output, d, newLine, locale);
        return output.ToString();
    }

    public static void WriteFlattenedASTDiagnosticMessage(TextWriter writer, Diagnostic diagnostic, string newline, Locale locale) =>
        WriteFlattenedDiagnosticMessage(writer, WrapASTDiagnostic(diagnostic), newline, locale);

    public static void WriteFlattenedDiagnosticMessage(TextWriter writer, IDiagnostic diagnostic, string newline, Locale locale)
    {
        writer.Write(diagnostic.Localize(locale));

        IDiagnostic[]? chains = diagnostic.MessageChain();
        if (chains != null)
        {
            foreach (IDiagnostic chain in chains)
            {
                FlattenDiagnosticMessageChain(writer, chain, newline, locale, 1 /*level*/);
            }
        }
    }

    internal static void FlattenDiagnosticMessageChain(TextWriter writer, IDiagnostic chain, string newLine, Locale locale, int level)
    {
        writer.Write(newLine);
        for (int i = 0; i < level; i++)
        {
            writer.Write("  ");
        }

        writer.Write(chain.Localize(locale));
        IDiagnostic[]? children = chain.MessageChain();
        if (children != null)
        {
            foreach (IDiagnostic child in children)
            {
                FlattenDiagnosticMessageChain(writer, child, newLine, locale, level + 1);
            }
        }
    }

    /// <summary>
    /// diagnosticPrefix returns the prefix shown before a diagnostic's code, e.g. "TS" for compiler diagnostics or a
    /// content mapper's custom source for its diagnostics.
    /// </summary>
    internal static string DiagnosticPrefix(IDiagnostic diagnostic)
    {
        string source = diagnostic.Source();
        if (source != "")
        {
            return source;
        }
        return "TS";
    }

    internal static string GetCategoryFormat(Category category) => category switch
    {
        Category.Error => ForegroundColorEscapeRed,
        Category.Warning => ForegroundColorEscapeYellow,
        Category.Suggestion => ForegroundColorEscapeGrey,
        Category.Message => ForegroundColorEscapeBlue,
        _ => throw new InvalidOperationException("Unhandled diagnostic category"),
    };

    internal static void WriteWithStyleAndReset(TextWriter output, string text, string formatStyle)
    {
        output.Write(formatStyle);
        output.Write(text);
        output.Write(ResetEscapeSequence);
    }

    public static void WriteLocation(TextWriter output, FileLike file, int pos, FormattingOptions? formatOpts, FormattedWriter writeWithStyleAndReset)
    {
        (int firstLine, int firstChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(file, pos);
        string relativeFileName;
        if (formatOpts != null)
        {
            relativeFileName = FormatFileNameRelativeTo(file.FileName(), formatOpts.CurrentDirectory, formatOpts.CaseSensitivity);
        }
        else
        {
            relativeFileName = file.FileName().AsString();
        }

        writeWithStyleAndReset(output, relativeFileName, ForegroundColorEscapeCyan);
        output.Write(':');
        writeWithStyleAndReset(output, (firstLine + 1).ToString(CultureInfo.InvariantCulture), ForegroundColorEscapeYellow);
        output.Write(':');
        writeWithStyleAndReset(output, (firstChar + 1).ToString(CultureInfo.InvariantCulture), ForegroundColorEscapeYellow);
    }

    // Some of these lived in watch.ts, but they're not specific to the watch API.

    public static void WriteErrorSummaryText(TextWriter output, ReadOnlySpan<IDiagnostic> allDiagnostics, FormattingOptions formatOpts)
    {
        // Roughly corresponds to 'getErrorSummaryText' from watch.ts

        ErrorSummary errorSummary = GetErrorSummary(allDiagnostics);
        int totalErrorCount = errorSummary.TotalErrorCount;
        if (totalErrorCount == 0)
        {
            return;
        }

        FileLike? firstFile = null;
        if (errorSummary.SortedFiles.Length > 0)
        {
            firstFile = errorSummary.SortedFiles[0];
        }
        // Go: errorSummary.ErrorsByFile[firstFile] (a lookup in a nil map or with a nil key yields nil)
        List<IDiagnostic>? firstFileErrors = null;
        if (firstFile != null)
        {
            errorSummary.ErrorsByFile?.TryGetValue(firstFile, out firstFileErrors);
        }
        string firstFileName = PrettyPathForFileError(firstFile, firstFileErrors, formatOpts);
        int numErroringFiles = errorSummary.ErrorsByFile == null ? 0 : errorSummary.ErrorsByFile.Count;

        string message;
        if (totalErrorCount == 1)
        {
            // Special-case a single error.
            if ((errorSummary.GlobalErrors != null && errorSummary.GlobalErrors.Count > 0) || firstFileName == "")
            {
                message = Diagnostics.Found_1_error.Localize(formatOpts.Locale);
            }
            else
            {
                message = Diagnostics.Found_1_error_in_0.Localize(formatOpts.Locale, firstFileName);
            }
        }
        else
        {
            switch (numErroringFiles)
            {
                case 0:
                    // No file-specific errors.
                    message = Diagnostics.Found_0_errors.Localize(formatOpts.Locale, totalErrorCount);
                    break;
                case 1:
                    // One file with errors.
                    message = Diagnostics.Found_0_errors_in_the_same_file_starting_at_Colon_1.Localize(formatOpts.Locale, totalErrorCount, firstFileName);
                    break;
                default:
                    // Multiple files with errors.
                    message = Diagnostics.Found_0_errors_in_1_files.Localize(formatOpts.Locale, totalErrorCount, numErroringFiles);
                    break;
            }
        }
        output.Write(formatOpts.NewLine);
        output.Write(message);
        output.Write(formatOpts.NewLine);
        output.Write(formatOpts.NewLine);
        if (numErroringFiles > 1)
        {
            WriteTabularErrorsDisplay(output, errorSummary, formatOpts);
            output.Write(formatOpts.NewLine);
        }
    }

    internal static ErrorSummary GetErrorSummary(ReadOnlySpan<IDiagnostic> diags)
    {
        int totalErrorCount = 0;
        List<IDiagnostic>? globalErrors = null;
        Dictionary<FileLike, List<IDiagnostic>>? errorsByFile = null;

        foreach (IDiagnostic diagnostic in diags)
        {
            if (diagnostic.Category() != Category.Error)
            {
                continue;
            }

            totalErrorCount++;
            if (diagnostic.File() == null)
            {
                globalErrors ??= [];
                globalErrors.Add(diagnostic);
            }
            else
            {
                // Go map keys compare interface values by identity.
                errorsByFile ??= new Dictionary<FileLike, List<IDiagnostic>>(ReferenceEqualityComparer.Instance);
                // Go: errorsByFile[diagnostic.File()] = append(errorsByFile[diagnostic.File()], diagnostic)
                // File() is evaluated twice (left key first); for a renamed/original-text file each call returns a new
                // object, so the lookup misses and the diagnostic is stored under a fresh key, exactly as in Go.
                FileLike key = diagnostic.File()!;
                errorsByFile.TryGetValue(diagnostic.File()!, out List<IDiagnostic>? list);
                list ??= [];
                list.Add(diagnostic);
                errorsByFile[key] = list;
            }
        }

        // !!!
        // Need an ordered map here, but sorting for consistency.
        FileLike[] sortedFiles;
        if (errorsByFile == null)
        {
            sortedFiles = [];
        }
        else
        {
            sortedFiles = new FileLike[errorsByFile.Count];
            errorsByFile.Keys.CopyTo(sortedFiles, 0);
            GoSort.SortFunc<FileLike>(sortedFiles, static (a, b) => a.FileName().Compare(b.FileName()));
        }

        return new ErrorSummary
        {
            TotalErrorCount = totalErrorCount,
            GlobalErrors = globalErrors,
            ErrorsByFile = errorsByFile,
            SortedFiles = sortedFiles,
        };
    }

    internal static void WriteTabularErrorsDisplay(TextWriter output, ErrorSummary errorSummary, FormattingOptions formatOpts)
    {
        FileLike[] sortedFiles = errorSummary.SortedFiles;

        int maxErrors = 0;
        if (errorSummary.ErrorsByFile != null)
        {
            foreach (List<IDiagnostic> errorsForFile in errorSummary.ErrorsByFile.Values)
            {
                maxErrors = Math.Max(maxErrors, errorsForFile.Count);
            }
        }

        // !!!
        // TODO (drosen): This was never localized.
        // Should make this better.
        string headerRow = Diagnostics.Errors_Files.Localize(formatOpts.Locale);
        // Go: len(strings.Split(headerRow, " ")[0])
        // UTF16: Go's len() is the UTF-8 byte length of the first field; kept as bytes for identical padding.
        ReadOnlySpan<char> header = headerRow;
        int space = header.IndexOf(' ');
        int leftColumnHeadingLength = Encoding.UTF8.GetByteCount(space < 0 ? header : header[..space]);
        int lengthOfBiggestErrorCount = DecimalLength(maxErrors);
        int leftPaddingGoal = Math.Max(leftColumnHeadingLength, lengthOfBiggestErrorCount);
        int headerPadding = Math.Max(lengthOfBiggestErrorCount - leftColumnHeadingLength, 0);

        WriteRepeated(output, ' ', headerPadding);
        output.Write(headerRow);
        output.Write(formatOpts.NewLine);

        foreach (FileLike file in sortedFiles)
        {
            List<IDiagnostic> fileErrors = errorSummary.ErrorsByFile![file];
            int errorCount = fileErrors.Count;

            // Go: fmt.Fprintf(output, "%*d  ", leftPaddingGoal, errorCount)
            WritePaddedInt(output, errorCount, leftPaddingGoal);
            output.Write("  ");
            output.Write(PrettyPathForFileError(file, fileErrors, formatOpts));
            output.Write(formatOpts.NewLine);
        }
    }

    internal static string PrettyPathForFileError(FileLike? file, List<IDiagnostic>? fileErrors, FormattingOptions formatOpts)
    {
        if (file == null || fileErrors == null || fileErrors.Count == 0)
        {
            return "";
        }
        int line = ScannerUtil.GetECMALineOfPosition(file, fileErrors[0].Pos());
        string fileName = FormatFileNameRelativeTo(file.FileName(), formatOpts.CurrentDirectory, formatOpts.CaseSensitivity);
        // Go: fmt.Sprintf("%s%s:%d%s", fileName, foregroundColorEscapeGrey, line+1, resetEscapeSequence)
        return fileName + ForegroundColorEscapeGrey + ":" + (line + 1).ToString(CultureInfo.InvariantCulture) + ResetEscapeSequence;
    }

    public static void WriteFormatDiagnostics(TextWriter output, ReadOnlySpan<IDiagnostic> diagnostics, FormattingOptions formatOpts)
    {
        foreach (IDiagnostic diagnostic in diagnostics)
        {
            WriteFormatDiagnostic(output, diagnostic, formatOpts);
        }
    }

    public static void WriteFormatDiagnostic(TextWriter output, IDiagnostic diagnostic, FormattingOptions formatOpts)
    {
        if (diagnostic.File() != null)
        {
            (int line, int character) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(diagnostic.File()!, diagnostic.Pos());
            RootedFilePath fileName = diagnostic.File()!.FileName();
            string relativeFileName = FormatFileNameRelativeTo(fileName, formatOpts.CurrentDirectory, formatOpts.CaseSensitivity);
            // Go: fmt.Fprintf(output, "%s(%d,%d): ", relativeFileName, line+1, int(character)+1)
            output.Write(relativeFileName);
            output.Write('(');
            WriteInt(output, line + 1);
            output.Write(',');
            WriteInt(output, character + 1);
            output.Write("): ");
        }

        // Go: fmt.Fprintf(output, "%s %s%d: ", diagnostic.Category().Name(), diagnosticPrefix(diagnostic), diagnostic.Code())
        output.Write(diagnostic.Category().Name());
        output.Write(' ');
        output.Write(DiagnosticPrefix(diagnostic));
        WriteInt(output, diagnostic.Code());
        output.Write(": ");
        WriteFlattenedDiagnosticMessage(output, diagnostic, formatOpts.NewLine, formatOpts.Locale);
        output.Write(formatOpts.NewLine);
    }

    public static void FormatDiagnosticsStatusWithColorAndTime(TextWriter output, string time, IDiagnostic diag, FormattingOptions formatOpts)
    {
        output.Write('[');
        WriteWithStyleAndReset(output, time, ForegroundColorEscapeGrey);
        output.Write("] ");
        WriteFlattenedDiagnosticMessage(output, diag, formatOpts.NewLine, formatOpts.Locale);
    }

    public static void FormatDiagnosticsStatusAndTime(TextWriter output, string time, IDiagnostic diag, FormattingOptions formatOpts)
    {
        // Go: fmt.Fprint(output, time, " - ") — Fprint adds no space between two string operands.
        output.Write(time);
        output.Write(" - ");
        WriteFlattenedDiagnosticMessage(output, diag, formatOpts.NewLine, formatOpts.Locale);
    }

    public static readonly int[] ScreenStartingCodes =
    [
        Diagnostics.Starting_compilation_in_watch_mode.Code(),
        Diagnostics.File_change_detected_Starting_incremental_compilation.Code(),
    ];

    public static bool TryClearScreen(TextWriter output, IDiagnostic diag, CompilerOptions options)
    {
        if (!options.PreserveWatchOutput.IsTrue() &&
            !options.ExtendedDiagnostics.IsTrue() &&
            !options.Diagnostics.IsTrue() &&
            ((ReadOnlySpan<int>)ScreenStartingCodes).Contains(diag.Code()))
        {
            output.Write("\u001B[2J\u001B[3J\u001B[H"); // Clear screen and move cursor to home position
            return true;
        }
        return false;
    }

    // ---- helpers standing in for fmt / strings / unicode ----------------------------------------------------------

    /// <summary>
    /// Go <c>unicode.IsSpace</c>: '\t', '\n', '\v', '\f', '\r', ' ', U+0085 (NEL), U+00A0 (NBSP) in the Latin-1 range,
    /// otherwise the Unicode White_Space property (U+1680, U+2000-U+200A, U+2028, U+2029, U+202F, U+205F, U+3000).
    /// All of these are BMP characters, so a UTF-16 unit test is exact (a surrogate is never a space).
    /// </summary>
    internal static bool IsGoSpace(char c)
    {
        if (c <= '\u00FF')
        {
            return c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u0085' or '\u00A0';
        }
        return c is '\u1680' or (>= '\u2000' and <= '\u200A') or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000';
    }

    /// <summary>Go: <c>strings.TrimRightFunc(s, unicode.IsSpace)</c>.</summary>
    internal static ReadOnlySpan<char> TrimRightGoSpace(ReadOnlySpan<char> s)
    {
        int end = s.Length;
        while (end > 0 && IsGoSpace(s[end - 1]))
        {
            end--;
        }
        return s[..end];
    }

    /// <summary>Writes <paramref name="s"/> with every '\t' replaced by ' ' (Go: <c>strings.ReplaceAll(s, "\t", " ")</c>).</summary>
    private static void WriteReplacingTabs(TextWriter writer, ReadOnlySpan<char> s)
    {
        while (true)
        {
            int tab = s.IndexOf('\t');
            if (tab < 0)
            {
                writer.Write(s);
                return;
            }
            writer.Write(s[..tab]);
            writer.Write(' ');
            s = s[(tab + 1)..];
        }
    }

    /// <summary>Go: <c>strings.Repeat(string(ch), count)</c> written directly; panics on a negative count like Go.</summary>
    private static void WriteRepeated(TextWriter writer, char ch, int count)
    {
        if (count < 0)
        {
            throw new InvalidOperationException("strings: negative Repeat count");
        }
        Span<char> chunk = stackalloc char[64];
        chunk.Fill(ch);
        while (count > 0)
        {
            int n = Math.Min(count, chunk.Length);
            writer.Write(chunk[..n]);
            count -= n;
        }
    }

    /// <summary>Go: <c>fmt.Fprintf(w, "%*s", width, s)</c> for ASCII <paramref name="s"/> (right-aligned, space padded).</summary>
    private static void WritePadded(TextWriter writer, string s, int width)
    {
        if (s.Length < width)
        {
            WriteRepeated(writer, ' ', width - s.Length);
        }
        writer.Write(s);
    }

    /// <summary>Go: <c>fmt.Fprintf(w, "%*d", width, value)</c>.</summary>
    private static void WritePaddedInt(TextWriter writer, int value, int width)
    {
        Span<char> buffer = stackalloc char[11];
        value.TryFormat(buffer, out int written, default, CultureInfo.InvariantCulture);
        if (written < width)
        {
            WriteRepeated(writer, ' ', width - written);
        }
        writer.Write(buffer[..written]);
    }

    /// <summary>Go: <c>fmt.Fprintf(w, "%d", value)</c>.</summary>
    private static void WriteInt(TextWriter writer, int value)
    {
        Span<char> buffer = stackalloc char[11];
        value.TryFormat(buffer, out int written, default, CultureInfo.InvariantCulture);
        writer.Write(buffer[..written]);
    }

    /// <summary>Go: <c>len(strconv.Itoa(value))</c>.</summary>
    private static int DecimalLength(int value)
    {
        Span<char> buffer = stackalloc char[11];
        value.TryFormat(buffer, out int written, default, CultureInfo.InvariantCulture);
        return written;
    }
}
