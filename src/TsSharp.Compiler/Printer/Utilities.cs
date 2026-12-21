// Ported from TypeScript v7.1.2: tsc/internal/printer/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Printing;

public static partial class PrinterUtil
{
    // TODO(port): the rest of utilities.go, in Go order, around these functions.

    internal static bool hasLeadingHash(string text)
    {
        return text.Length > 0 && text[0] == '#';
    }

    internal static string removeLeadingHash(string text)
    {
        if (hasLeadingHash(text))
        {
            return text[1..];
        }
        else
        {
            return text;
        }
    }

    internal static string ensureLeadingHash(string text)
    {
        if (hasLeadingHash(text))
        {
            return text;
        }
        else
        {
            return "#" + text;
        }
    }

    public static string FormatGeneratedName(bool privateName, string prefix, string @base, string suffix)
    {
        var name = removeLeadingHash(prefix ?? "") + removeLeadingHash(@base ?? "") + removeLeadingHash(suffix ?? "");
        if (privateName)
        {
            return ensureLeadingHash(name);
        }
        return name;
    }

    internal static int findSpanEndWithEmitContext<T>(EmitContext c, T[] array, Func<EmitContext, T, bool> test, int start)
    {
        var i = start;
        var len = array?.Length ?? 0;
        while (i < len && test(c, array[i]))
        {
            i++;
        }
        return i;
    }

    internal static int findSpanEnd<T>(T[] array, Func<T, bool> test, int start)
    {
        var i = start;
        var len = array?.Length ?? 0;
        while (i < len && test(array[i]))
        {
            i++;
        }
        return i;
    }

    // ---- TODO(port) stub surface: signatures are the contract the printer is written against; bodies to be ported ----

    internal static void encodeJsxCharacterEntity(TextBuffer b, int charCode) => throw new NotImplementedException("port: printer/utilities.go:encodeJsxCharacterEntity");
    internal static void encodeUtf16EscapeSequence(TextBuffer b, int charCode) => throw new NotImplementedException("port: printer/utilities.go:encodeUtf16EscapeSequence");
    internal static void escapeStringWorker(string s, QuoteChar quoteChar, getLiteralTextFlags flags, TextBuffer b) => throw new NotImplementedException("port: printer/utilities.go:escapeStringWorker");
    public static string EscapeString(string s, QuoteChar quoteChar) => throw new NotImplementedException("port: printer/utilities.go:EscapeString");
    internal static string escapeNonAsciiString(string s, QuoteChar quoteChar) => throw new NotImplementedException("port: printer/utilities.go:escapeNonAsciiString");
    internal static string escapeJsxAttributeString(string s, QuoteChar quoteChar) => throw new NotImplementedException("port: printer/utilities.go:escapeJsxAttributeString");
    internal static bool canUseOriginalText(Node node, getLiteralTextFlags flags) => throw new NotImplementedException("port: printer/utilities.go:canUseOriginalText");
    /// <summary>PERF: returns a span (a slice of the source text when the original text is used; Go substrings are free).</summary>
    internal static ReadOnlySpan<char> getLiteralText(Node node, SourceFile sourceFile, getLiteralTextFlags flags) => throw new NotImplementedException("port: printer/utilities.go:getLiteralText");
    internal static bool isNotPrologueDirective(Node node) => throw new NotImplementedException("port: printer/utilities.go:isNotPrologueDirective");
    public static bool RangeIsOnSingleLine(TextRange r, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:RangeIsOnSingleLine");
    public static bool RangeStartPositionsAreOnSameLine(TextRange range1, TextRange range2, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:RangeStartPositionsAreOnSameLine");
    internal static bool rangeEndPositionsAreOnSameLine(TextRange range1, TextRange range2, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:rangeEndPositionsAreOnSameLine");
    internal static bool rangeStartIsOnSameLineAsRangeEnd(TextRange range1, TextRange range2, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:rangeStartIsOnSameLineAsRangeEnd");
    internal static bool rangeEndIsOnSameLineAsRangeStart(TextRange range1, TextRange range2, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:rangeEndIsOnSameLineAsRangeStart");
    internal static int getStartPositionOfRange(TextRange r, SourceFile sourceFile, bool includeComments) => throw new NotImplementedException("port: printer/utilities.go:getStartPositionOfRange");
    public static bool PositionsAreOnSameLine(int pos1, int pos2, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:PositionsAreOnSameLine");
    public static int GetLinesBetweenPositions(SourceFile sourceFile, int pos1, int pos2) => throw new NotImplementedException("port: printer/utilities.go:GetLinesBetweenPositions");
    internal static int getLinesBetweenRangeEndAndRangeStart(TextRange range1, TextRange range2, SourceFile sourceFile, bool includeSecondRangeComments) => throw new NotImplementedException("port: printer/utilities.go:getLinesBetweenRangeEndAndRangeStart");
    internal static int getLinesBetweenPositionAndPrecedingNonWhitespaceCharacter(int pos, int stopPos, SourceFile sourceFile, bool includeComments) => throw new NotImplementedException("port: printer/utilities.go:getLinesBetweenPositionAndPrecedingNonWhitespaceCharacter");
    internal static int getLinesBetweenPositionAndNextNonWhitespaceCharacter(int pos, int stopPos, SourceFile sourceFile, bool includeComments) => throw new NotImplementedException("port: printer/utilities.go:getLinesBetweenPositionAndNextNonWhitespaceCharacter");
    internal static int getPreviousNonWhitespacePosition(int pos, int stopPos, SourceFile sourceFile) => throw new NotImplementedException("port: printer/utilities.go:getPreviousNonWhitespacePosition");
    internal static bool siblingNodePositionsAreComparable(EmitContext emitContext, Node previousNode, Node nextNode) => throw new NotImplementedException("port: printer/utilities.go:siblingNodePositionsAreComparable");
    internal static NodeList getContainingNodeArray(Node node) => throw new NotImplementedException("port: printer/utilities.go:getContainingNodeArray");
    internal static bool canHaveDecorators(Node node) => throw new NotImplementedException("port: printer/utilities.go:canHaveDecorators");
    internal static bool originalNodesHaveSameParent(EmitContext emitContext, Node nodeA, Node nodeB) => throw new NotImplementedException("port: printer/utilities.go:originalNodesHaveSameParent");
    /// <summary>Go: <c>tryGetEnd(node interface{ End() int })</c>; node is a Node, NodeList or ModifierList (or null).</summary>
    internal static (int, bool) tryGetEnd(object node) => throw new NotImplementedException("port: printer/utilities.go:tryGetEnd");
    internal static int greatestEnd(int end, params ReadOnlySpan<object> nodes) => throw new NotImplementedException("port: printer/utilities.go:greatestEnd");
    internal static Node skipSynthesizedParentheses(Node node) => throw new NotImplementedException("port: printer/utilities.go:skipSynthesizedParentheses");
    internal static bool isNewExpressionWithoutArguments(Node node) => throw new NotImplementedException("port: printer/utilities.go:isNewExpressionWithoutArguments");
    internal static bool hasUnparenthesizedCallAtStartOfMemberChain(Node node) => throw new NotImplementedException("port: printer/utilities.go:hasUnparenthesizedCallAtStartOfMemberChain");
    internal static bool isBinaryOperation(Node node, Kind token) => throw new NotImplementedException("port: printer/utilities.go:isBinaryOperation");
    internal static bool isSynthesizedForEmit(Node node) => throw new NotImplementedException("port: printer/utilities.go:isSynthesizedForEmit");
    internal static bool mixingBinaryOperatorsRequiresParentheses(Kind a, Kind b) => throw new NotImplementedException("port: printer/utilities.go:mixingBinaryOperatorsRequiresParentheses");
    internal static bool isImmediatelyInvokedFunctionExpressionOrArrowFunction(Node node) => throw new NotImplementedException("port: printer/utilities.go:isImmediatelyInvokedFunctionExpressionOrArrowFunction");
    internal static bool isASCIIWordCharacter(int ch) => throw new NotImplementedException("port: printer/utilities.go:isASCIIWordCharacter");
    internal static string makeIdentifierFromModuleName(string moduleName) => throw new NotImplementedException("port: printer/utilities.go:makeIdentifierFromModuleName");
    internal static void skipWhiteSpaceSingleLine(string text, ref int pos) => throw new NotImplementedException("port: printer/utilities.go:skipWhiteSpaceSingleLine");
    internal static bool matchWhiteSpaceSingleLine(string text, ref int pos) => throw new NotImplementedException("port: printer/utilities.go:matchWhiteSpaceSingleLine");
    internal static bool matchRune(string text, ref int pos, char expected) => throw new NotImplementedException("port: printer/utilities.go:matchRune");
    internal static bool matchString(string text, ref int pos, string expected) => throw new NotImplementedException("port: printer/utilities.go:matchString");
    internal static bool matchQuotedString(string text, ref int pos) => throw new NotImplementedException("port: printer/utilities.go:matchQuotedString");
    public static bool IsRecognizedTripleSlashComment(string text, CommentRange commentRange) => throw new NotImplementedException("port: printer/utilities.go:IsRecognizedTripleSlashComment");
    internal static bool isJSDocLikeText(string text, CommentRange comment) => throw new NotImplementedException("port: printer/utilities.go:isJSDocLikeText");
    public static bool IsPinnedComment(string text, CommentRange comment) => throw new NotImplementedException("port: printer/utilities.go:IsPinnedComment");
    internal static int calculateIndent(string text, int pos, int end) => throw new NotImplementedException("port: printer/utilities.go:calculateIndent");
}

[Flags]
internal enum getLiteralTextFlags
{
    None = 0,
    NeverAsciiEscape = 1 << 0,
    JsxAttributeEscape = 1 << 1,
    TerminateUnterminatedLiterals = 1 << 2,
    AllowNumericSeparator = 1 << 3,
}

public enum QuoteChar
{
    SingleQuote = '\'',
    DoubleQuote = '"',
    Backtick = '`',
}
