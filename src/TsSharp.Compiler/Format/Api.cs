// Ported from TypeScript v7.1.2: tsc/internal/format/api.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public enum FormatRequestKind : byte
{
    FormatDocument,
    FormatSelection,
    FormatOnEnter,
    FormatOnSemicolon,
    FormatOnOpeningCurlyBrace,
    FormatOnClosingCurlyBrace,
}

/// <summary>
/// Go: package <c>format</c>. Every entry point returns the edits in the order Go records them. That is not always the
/// order of their positions, so a caller that needs sorted edits has to sort them. An empty list stands for Go's nil and
/// empty slices alike.
/// </summary>
public static partial class FormatUtil
{
    // Context keys are compared by reference (Go: the constants formatOptionsKey and formatNewlineKey).
    private static readonly object formatOptionsKey = new();
    private static readonly object formatNewlineKey = new();

    public static Context WithFormatCodeSettings(Context ctx, FormatCodeSettings options, string newLine)
    {
        ctx = Context.WithValue(ctx, formatOptionsKey, options);
        ctx = Context.WithValue(ctx, formatNewlineKey, newLine);
        // In strada, the rules map was both globally cached *and* cached into the context, for some reason. We skip that here and just use the global one.
        return ctx;
    }

    public static FormatCodeSettings GetFormatCodeSettingsFromContext(Context ctx) =>
        (FormatCodeSettings)ctx.Value(formatOptionsKey) ?? LsUtilities.GetDefaultFormatCodeSettings();

    // TODO: Move into broader LS - more than just the formatter uses the newline editor setting/host new line
    public static string GetNewLineOrDefaultFromContext(Context ctx)
    {
        var opt = GetFormatCodeSettingsFromContext(ctx);
        if (opt.NewLineCharacter.Length > 0)
        {
            return opt.NewLineCharacter;
        }
        // Go panics if the context has no new line at all.
        var host = (string)ctx.Value(formatNewlineKey);
        return string.IsNullOrEmpty(host) ? "\n" : host;
    }

    public static List<TextChange> FormatSpan(Context ctx, TextRange span, SourceFile file, FormatRequestKind kind)
    {
        // find the smallest node that fully wraps the range and compute the initial indentation for the node
        var enclosingNode = findEnclosingNode(span, file);
        var opts = GetFormatCodeSettingsFromContext(ctx);

        return FormattingScanner.Run(
            file.Text(),
            file.LanguageVariant,
            getScanStartPosition(enclosingNode, span, file),
            span.End,
            new FormatSpanWorker(
                opts,
                GetNewLineOrDefaultFromContext(ctx),
                span,
                enclosingNode,
                GetIndentationForNode(enclosingNode, span, file, opts),
                getOwnOrInheritedDelta(enclosingNode, opts, file),
                kind,
                new RangeErrors(file.Diagnostics(), span),
                file));
    }

    /// <summary>
    /// FormatNodeGivenIndentation formats a printed fragment using node as its traversal
    /// root and file as its text context, including comments outside the node's range.
    /// </summary>
    public static List<TextChange> FormatNodeGivenIndentation(Context ctx, Node node, SourceFile file, LanguageVariant languageVariant, int initialIndentation, int delta)
    {
        var textRange = new TextRange(0, file.Text().Length);
        return FormattingScanner.Run(
            file.Text(),
            languageVariant,
            textRange.Pos,
            textRange.End,
            new FormatSpanWorker(
                GetFormatCodeSettingsFromContext(ctx),
                GetNewLineOrDefaultFromContext(ctx),
                textRange,
                node,
                initialIndentation,
                delta,
                FormatRequestKind.FormatSelection,
                default, // assume that node does not have any errors
                file));
    }

    internal static List<TextChange> formatNodeLines(Context ctx, SourceFile sourceFile, Node node, FormatRequestKind requestKind)
    {
        if (node == null)
        {
            return [];
        }
        var tokenStart = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false);
        var lineStart = GetLineStartPositionForPosition(tokenStart, sourceFile);
        return FormatSpan(ctx, new TextRange(lineStart, node.End()), sourceFile, requestKind);
    }

    public static List<TextChange> FormatDocument(Context ctx, SourceFile sourceFile) =>
        FormatSpan(ctx, new TextRange(0, sourceFile.End()), sourceFile, FormatRequestKind.FormatDocument);

    public static List<TextChange> FormatSelection(Context ctx, SourceFile sourceFile, int start, int end) =>
        FormatSpan(ctx, new TextRange(GetLineStartPositionForPosition(start, sourceFile), end), sourceFile, FormatRequestKind.FormatSelection);

    public static List<TextChange> FormatOnOpeningCurly(Context ctx, SourceFile sourceFile, int position)
    {
        var openingCurly = findImmediatelyPrecedingTokenOfKind(position, Kind.OpenBraceToken, sourceFile);
        if (openingCurly == null)
        {
            return [];
        }
        var curlyBraceRange = openingCurly.Parent;
        var outermostNode = findOutermostNodeWithinListLevel(curlyBraceRange);
        // We limit the span to end at the opening curly to handle the case where
        // the brace matched to that just typed will be incorrect after further edits.
        // For example, we could type the opening curly for the following method
        // body without brace-matching activated:
        // ```
        // class C {
        //     foo()
        // }
        // ```
        // and we wouldn't want to move the closing brace.
        var textRange = new TextRange(GetLineStartPositionForPosition(ScannerUtil.GetTokenPosOfNode(outermostNode, sourceFile, false), sourceFile), position);
        return FormatSpan(ctx, textRange, sourceFile, FormatRequestKind.FormatOnOpeningCurlyBrace);
    }

    public static List<TextChange> FormatOnClosingCurly(Context ctx, SourceFile sourceFile, int position)
    {
        var precedingToken = findImmediatelyPrecedingTokenOfKind(position, Kind.CloseBraceToken, sourceFile);
        return formatNodeLines(ctx, sourceFile, findOutermostNodeWithinListLevel(precedingToken), FormatRequestKind.FormatOnClosingCurlyBrace);
    }

    public static List<TextChange> FormatOnSemicolon(Context ctx, SourceFile sourceFile, int position)
    {
        var semicolon = findImmediatelyPrecedingTokenOfKind(position, Kind.SemicolonToken, sourceFile);
        return formatNodeLines(ctx, sourceFile, findOutermostNodeWithinListLevel(semicolon), FormatRequestKind.FormatOnSemicolon);
    }

    public static List<TextChange> FormatOnEnter(Context ctx, SourceFile sourceFile, int position)
    {
        var line = ScannerUtil.GetECMALineOfPosition(sourceFile, position);
        if (line == 0)
        {
            return [];
        }
        var text = sourceFile.Text();
        // get start position for the previous line
        var startPos = ScannerUtil.GetECMALineStarts(sourceFile)[line - 1];
        // After the enter key, the cursor is now at a new line. The new line may or may not contain non-whitespace characters.
        // If the new line has only whitespaces, we won't want to format this line, because that would remove the indentation as
        // trailing whitespaces. So the end of the formatting span should be the later one between:
        //  1. the end of the previous line
        //  2. the last non-whitespace character in the current line
        var endOfFormatSpan = ScannerUtil.GetECMAEndLinePosition(sourceFile, line);
        // UTF16: Go moves back byte by byte and decodes at each byte. Inside a multi-byte character that gives an invalid
        // rune, which is no white space, so only ASCII white space is ever backed over.
        while (endOfFormatSpan > startPos && isTrimmedWhiteSpace(text[endOfFormatSpan]))
        {
            endOfFormatSpan--;
        }

        // if the character at the end of the span is a line break, we shouldn't include it, because it indicates we don't want to
        // touch the current line at all. Also, on some OSes the line break consists of two characters (\r\n), we should test if the
        // previous character before the end of format span is line break character as well.
        // UTF16: for the same reason Go sees only the ASCII line breaks here.
        if (text[endOfFormatSpan] is '\n' or '\r')
        {
            endOfFormatSpan--;
        }

        var span = new TextRange(
            startPos,
            // end value is exclusive so add 1 to the result
            endOfFormatSpan + 1);

        return FormatSpan(ctx, span, sourceFile, FormatRequestKind.FormatOnEnter);
    }

    /// <summary>The white space the formatter removes at the end of a line: the ASCII part of <c>IsWhiteSpaceSingleLine</c>.</summary>
    internal static bool isTrimmedWhiteSpace(char ch) => ch is ' ' or '\t' or '\v' or '\f';
}
