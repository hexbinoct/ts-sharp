// Ported from TypeScript v7.1.2: tsc/internal/printer/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.TsPath;

namespace TsSharp.Printing;

public static partial class PrinterUtil
{
    // Go: jsxEscapedCharsMap / escapedCharsMap are maps keyed by rune; here they are the switches in
    // escapeStringWorker (writeJsxEscapedChar / tryGetEscapedChar), which keep the same entries.

    /// <summary>Go: <c>jsxEscapedCharsMap</c>.</summary>
    private static string jsxEscapedChar(int ch) => ch switch
    {
        '"' => "&quot;",
        '\'' => "&apos;",
        _ => null,
    };

    /// <summary>Go: <c>escapedCharsMap</c>.</summary>
    private static string escapedChar(int ch) => ch switch
    {
        '\t' => @"\t",
        '\v' => @"\v",
        '\f' => @"\f",
        '\b' => @"\b",
        '\r' => @"\r",
        '\n' => @"\n",
        '\\' => @"\\",
        '"' => "\\\"",
        '\'' => @"\'",
        '`' => "\\`",
        '$' => @"\$", // when quoteChar == '`'
        '\u2028' => @"\u2028", // lineSeparator
        '\u2029' => @"\u2029", // paragraphSeparator
        '\u0085' => @"\u0085", // nextLine
        _ => null,
    };

    internal static void encodeJsxCharacterEntity(TextBuffer b, int charCode)
    {
        // Go: strings.ToUpper(strconv.FormatUint(uint64(charCode), 16))
        Span<char> hex = stackalloc char[16];
        ((ulong)(long)charCode).TryFormat(hex, out var n, "X", CultureInfo.InvariantCulture);
        b.Append("&#x");
        b.Append(hex[..n]);
        b.Append(';');
    }

    internal static void encodeUtf16EscapeSequence(TextBuffer b, int charCode)
    {
        // Go: strings.ToUpper(strconv.FormatUint(uint64(charCode), 16)), left-padded with '0' to 4 digits ("X4").
        Span<char> hex = stackalloc char[16];
        ((ulong)(long)charCode).TryFormat(hex, out var n, "X4", CultureInfo.InvariantCulture);
        b.Append(@"\u");
        b.Append(hex[..n]);
    }

    // PERF: chars that can possibly need escaping, used to skip runs of plain text with a vectorized search. Every char
    // for which needsEscape can return true is a candidate (the exact decision is still made by needsEscape).
    // NeverAsciiEscape: C0 controls, the quote chars, '\\', '$', U+0085, U+2028, U+2029 and the surrogates.
    private static readonly SearchValues<char> s_escapeCandidatesNeverAscii = SearchValues.Create(buildNeverAsciiCandidates());

    // Otherwise every non-ASCII char is a candidate as well: a candidate is any char outside this set of safe chars
    // (printable ASCII and DEL, without the quote chars, '\\' and '$').
    private static readonly SearchValues<char> s_escapeSafeAscii = SearchValues.Create(buildSafeAscii());

    private static char[] buildNeverAsciiCandidates()
    {
        var chars = new char[0x20 + 9 + 0x800];
        var n = 0;
        for (var c = 0; c < 0x20; c++)
        {
            chars[n++] = (char)c;
        }
        foreach (var c in "\"'`\\$\u0085\u2028\u2029")
        {
            chars[n++] = c;
        }
        chars[n++] = AstUtil.InternalSymbolNamePrefixChar;
        for (var c = 0xD800; c <= 0xDFFF; c++)
        {
            chars[n++] = (char)c;
        }
        return chars;
    }

    private static char[] buildSafeAscii()
    {
        var chars = new char[0x60];
        var n = 0;
        for (var c = 0x20; c <= 0x7F; c++)
        {
            if (c is not ('"' or '\'' or '`' or '\\' or '$'))
            {
                chars[n++] = (char)c;
            }
        }
        return chars.AsSpan(0, n).ToArray();
    }

    /// <summary>Index (at or after <paramref name="i"/>) of the next char that may need escaping, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int nextEscapeCandidate(ReadOnlySpan<char> s, int i, getLiteralTextFlags flags)
    {
        var rest = s[i..];
        var index = (flags & getLiteralTextFlags.NeverAsciiEscape) != 0
            ? rest.IndexOfAny(s_escapeCandidatesNeverAscii)
            : rest.IndexOfAnyExcept(s_escapeSafeAscii);
        return index < 0 ? -1 : i + index;
    }

    /// <summary>The first half of Go's escapeStringWorker loop body: whether the code point <paramref name="ch"/> at
    /// <paramref name="i"/> must be escaped.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool needsEscape(ReadOnlySpan<char> s, int i, int ch, QuoteChar quoteChar, getLiteralTextFlags flags)
    {
        if (ch >= 0xD800 && ch <= 0xDFFF)
        {
            // A lone surrogate (Go: the surrogate sentinel decoded by stringutil.DecodeJSStringRune).
            return true;
        }
        if (ch == AstUtil.InternalSymbolNamePrefixChar)
        {
            // Go: `else if ch == utf8.RuneError && size == 1`, a stray byte that is not valid UTF-8. The only such byte
            // that reaches the printer is the internal symbol name prefix "\xFE", which is U+FFFE here (see
            // AstUtil.InternalSymbolNamePrefix).
            return true;
        }

        // This consists of the first 19 unprintable ASCII characters, canonical escapes, lineSeparator,
        // paragraphSeparator, and nextLine. The latter three are just desirable to suppress new lines in
        // the language service. These characters should be escaped when printing, and if any characters are added,
        // `escapedCharsMap` and/or `jsxEscapedCharsMap` must be updated. Note that this *does not* include the 'delete'
        // character. There is no reason for this other than that JSON.stringify does not handle it either.
        if (ch == '\\')
        {
            return (flags & getLiteralTextFlags.JsxAttributeEscape) == 0;
        }
        if (ch == '$')
        {
            return quoteChar == QuoteChar.Backtick && i + 1 < s.Length && s[i + 1] == '{';
        }
        if (ch == (int)quoteChar || ch == '\u2028' || ch == '\u2029' || ch == '\u0085' || ch == '\r')
        {
            return true;
        }
        if (ch == '\n')
        {
            // Template strings preserve simple LF newlines, still encode CRLF (or CR).
            return quoteChar != QuoteChar.Backtick;
        }
        return ch <= '\u001f' || (flags & getLiteralTextFlags.NeverAsciiEscape) == 0 && ch > '\u007f';
    }

    /// <summary>
    /// Based heavily on the abstract 'Quote'/'QuoteJSONString' operation from ECMA-262 (24.3.2.2),
    /// but augmented for a few select characters (e.g. lineSeparator, paragraphSeparator, nextLine)
    /// Note that this doesn't actually wrap the input in double quotes.
    /// </summary>
    /// <remarks>
    /// Go iterates runes (<c>stringutil.DecodeJSStringRune</c>); this iterates code points (a valid surrogate pair is one
    /// code point, a lone surrogate is itself), so sizes are UTF-16 lengths. Go strings carry lone surrogates as 3-byte
    /// sentinels that decode to the surrogate value, which is exactly what CodePointAt yields for a lone surrogate.
    /// </remarks>
    internal static void escapeStringWorker(ReadOnlySpan<char> s, QuoteChar quoteChar, getLiteralTextFlags flags, TextBuffer b)
    {
        var pos = 0;
        var i = 0;
        while (i < s.Length)
        {
            // PERF: Go decodes every rune; skipping straight to the next candidate visits the same escapes.
            var next = nextEscapeCandidate(s, i, flags);
            if (next < 0)
            {
                i = s.Length;
                break;
            }
            i = next;

            var ch = CharUtil.CodePointAt(s, i, out var size);

            if (needsEscape(s, i, ch, quoteChar, flags))
            {
                if (pos < i)
                {
                    // Write string up to this point
                    b.Append(s[pos..i]);
                }

                if ((flags & getLiteralTextFlags.JsxAttributeEscape) != 0)
                {
                    if (ch == 0)
                    {
                        b.Append("&#0;");
                    }
                    else if (jsxEscapedChar(ch) is { } match)
                    {
                        b.Append(match);
                    }
                    else
                    {
                        // (The internal symbol name prefix is Go's stray "\xFE" byte, decoded as utf8.RuneError.)
                        encodeJsxCharacterEntity(b, ch == AstUtil.InternalSymbolNamePrefixChar ? 0xFFFD : ch);
                    }
                }
                else
                {
                    if (ch == '\r' && quoteChar == QuoteChar.Backtick && i + 1 < s.Length && s[i + 1] == '\n')
                    {
                        // Template strings preserve simple LF newlines, but still must escape CRLF. Left alone, the
                        // above cases for `\r` and `\n` would inadvertently escape CRLF as two independent characters.
                        size++;
                        b.Append(@"\r\n");
                    }
                    else if (ch > 0xffff)
                    {
                        // encode as surrogate pair
                        ch -= 0x10000;
                        encodeUtf16EscapeSequence(b, ((ch & 0b11111111110000000000) >> 10) + 0xD800);
                        encodeUtf16EscapeSequence(b, (ch & 0b00000000001111111111) + 0xDC00);
                    }
                    else if (ch >= 0xD800 && ch <= 0xDFFF)
                    {
                        encodeUtf16EscapeSequence(b, ch);
                    }
                    else if (ch == AstUtil.InternalSymbolNamePrefixChar)
                    {
                        // Go decodes the stray "\xFE" byte as utf8.RuneError and escapes that.
                        encodeUtf16EscapeSequence(b, 0xFFFD);
                    }
                    else if (ch == 0)
                    {
                        if (i + 1 < s.Length && StringUtil.IsDigit(s[i + 1]))
                        {
                            // If the null character is followed by digits, print as a hex escape to prevent the result from
                            // parsing as an octal (which is forbidden in strict mode)
                            b.Append(@"\x00");
                        }
                        else
                        {
                            // Otherwise, keep printing a literal \0 for the null character
                            b.Append(@"\0");
                        }
                    }
                    else
                    {
                        if (escapedChar(ch) is { } match)
                        {
                            b.Append(match);
                        }
                        else
                        {
                            encodeUtf16EscapeSequence(b, ch);
                        }
                    }
                }
                pos = i + size;
            }

            i += size;
        }

        if (pos < i)
        {
            b.Append(s[pos..]);
        }
    }

    // Go builds each result in a fresh strings.Builder; a per-thread TextBuffer is reused instead.
    [ThreadStatic]
    private static TextBuffer t_escapeBuffer;

    private static TextBuffer rentEscapeBuffer()
    {
        var b = t_escapeBuffer ?? new TextBuffer();
        t_escapeBuffer = null; // re-entrancy safe: a nested renter gets its own buffer
        return b;
    }

    private static string returnEscapeBuffer(TextBuffer b)
    {
        var result = b.ToString();
        if (b.Length > 64 * 1024)
        {
            b.Dispose(); // don't pin huge arrays to the thread
        }
        else
        {
            b.Clear();
            t_escapeBuffer = b;
        }
        return result;
    }

    private static string escapeStringToString(string s, QuoteChar quoteChar, getLiteralTextFlags flags)
    {
        var text = s.AsSpan();
        var first = nextEscapeCandidate(text, 0, flags);
        while (first >= 0)
        {
            var ch = CharUtil.CodePointAt(text, first, out var size);
            if (needsEscape(text, first, ch, quoteChar, flags))
            {
                break;
            }
            first = first + size < text.Length ? nextEscapeCandidate(text, first + size, flags) : -1;
        }
        if (first < 0)
        {
            // PERF: nothing to escape; Go returns a copy with the same contents.
            return s ?? "";
        }
        var b = rentEscapeBuffer();
        b.EnsureCapacity(text.Length + 2);
        b.Append(text[..first]);
        escapeStringWorker(text[first..], quoteChar, flags, b);
        return returnEscapeBuffer(b);
    }

    public static string EscapeString(string s, QuoteChar quoteChar)
    {
        return escapeStringToString(s, quoteChar, getLiteralTextFlags.NeverAsciiEscape);
    }

    internal static string escapeNonAsciiString(string s, QuoteChar quoteChar)
    {
        return escapeStringToString(s, quoteChar, getLiteralTextFlags.None);
    }

    internal static string escapeJsxAttributeString(string s, QuoteChar quoteChar)
    {
        return escapeStringToString(s, quoteChar, getLiteralTextFlags.JsxAttributeEscape | getLiteralTextFlags.NeverAsciiEscape);
    }

    internal static bool canUseOriginalText(Node node, getLiteralTextFlags flags)
    {
        // A synthetic node has no original text, nor does a node without a parent as we would be unable to find the
        // containing SourceFile. We also cannot use the original text if the literal was unterminated and the caller has
        // requested proper termination of unterminated literals
        if (AstUtil.NodeIsSynthesized(node) || node.Parent == null || (flags & getLiteralTextFlags.TerminateUnterminatedLiterals) != 0 && AstUtil.IsUnterminatedLiteral(node))
        {
            return false;
        }

        if (node.Kind == Kind.NumericLiteral)
        {
            var tokenFlags = node.AsNumericLiteral().TokenFlags;
            // For a numeric literal, we cannot use the original text if the original text was an invalid literal
            if ((tokenFlags & TokenFlags.IsInvalid) != 0)
            {
                return false;
            }
            // We also cannot use the original text if the literal contains numeric separators, but numeric separators
            // are not permitted
            if ((tokenFlags & TokenFlags.ContainsSeparator) != 0)
            {
                return (flags & getLiteralTextFlags.AllowNumericSeparator) != 0;
            }
        }

        // Finally, we do not use the original text of a BigInt literal
        // TODO(rbuckton): The reason as to why we do not use the original text for bigints is not mentioned in the
        // original compiler source. It could be that this is no longer necessary, in which case bigint literals should
        // use the same code path as numeric literals, above
        return node.Kind != Kind.BigIntLiteral;
    }

    /// <summary>PERF: returns a span (a slice of the source text when the original text is used; Go substrings are free).</summary>
    internal static ReadOnlySpan<char> getLiteralText(Node node, SourceFile sourceFile, getLiteralTextFlags flags)
    {
        // If we don't need to downlevel and we can reach the original source text using
        // the node's parent reference, then simply get the text as it was originally written.
        if (sourceFile != null && canUseOriginalText(node, flags))
        {
            return getSourceTextOfNodeFromSourceFile(sourceFile, node, false /*includeTrivia*/);
        }

        // If we can't reach the original source text, use the canonical form if it's a number,
        // or a (possibly escaped) quoted form of the original text if it's string-like.
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            {
                var b = rentEscapeBuffer();
                QuoteChar quoteChar;
                if ((node.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) != 0)
                {
                    quoteChar = QuoteChar.SingleQuote;
                }
                else
                {
                    quoteChar = QuoteChar.DoubleQuote;
                }

                var text = node.Text();

                // Write leading quote character
                b.EnsureCapacity(text.Length + 2);
                b.Append((char)quoteChar);

                // Write text
                escapeStringWorker(text, quoteChar, flags, b);

                // Write trailing quote character
                b.Append((char)quoteChar);
                return returnEscapeBuffer(b);
            }

            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateHead:
            case Kind.TemplateMiddle:
            case Kind.TemplateTail:
            {
                // If a NoSubstitutionTemplateLiteral appears to have a substitution in it, the original text
                // had to include a backslash: `not \${a} substitution`.
                var b = rentEscapeBuffer();
                var text = node.Text() ?? "";
                var rawText = node.TemplateLiteralLikeData().RawText ?? "";
                var raw = rawText.Length > 0 || text.Length == 0;

                int textLen;
                if (raw)
                {
                    textLen = rawText.Length;
                }
                else
                {
                    textLen = text.Length;
                }

                // Write leading quote character
                switch (node.Kind)
                {
                    case Kind.NoSubstitutionTemplateLiteral:
                        b.EnsureCapacity(2 + textLen);
                        b.Append('`');
                        break;
                    case Kind.TemplateHead:
                        b.EnsureCapacity(3 + textLen);
                        b.Append('`');
                        break;
                    case Kind.TemplateMiddle:
                        b.EnsureCapacity(3 + textLen);
                        b.Append('}');
                        break;
                    case Kind.TemplateTail:
                        b.EnsureCapacity(2 + textLen);
                        b.Append('}');
                        break;
                }

                // Write text
                if (rawText.Length > 0 || text.Length == 0)
                {
                    // If rawText is set, it is expected to be valid.
                    b.Append(rawText);
                }
                else
                {
                    escapeStringWorker(text, QuoteChar.Backtick, flags, b);
                }

                // Write trailing quote character
                switch (node.Kind)
                {
                    case Kind.NoSubstitutionTemplateLiteral:
                        b.Append('`');
                        break;
                    case Kind.TemplateHead:
                        b.Append("${");
                        break;
                    case Kind.TemplateMiddle:
                        b.Append("${");
                        break;
                    case Kind.TemplateTail:
                        b.Append('`');
                        break;
                }
                return returnEscapeBuffer(b);
            }

            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
                return node.Text();

            case Kind.RegularExpressionLiteral:
                if ((flags & getLiteralTextFlags.TerminateUnterminatedLiterals) != 0 && AstUtil.IsUnterminatedLiteral(node))
                {
                    var text = node.Text() ?? "";
                    if (text.Length > 0 && text[^1] == '\\')
                    {
                        return string.Concat(text, " /");
                    }
                    else
                    {
                        return string.Concat(text, "/");
                    }
                }
                return node.Text();

            default:
                throw new InvalidOperationException("Unsupported LiteralLikeNode");
        }
    }

    internal static bool isNotPrologueDirective(Node node)
    {
        return !AstUtil.IsPrologueDirective(node);
    }

    public static bool RangeIsOnSingleLine(TextRange r, SourceFile sourceFile)
    {
        return rangeStartIsOnSameLineAsRangeEnd(r, r, sourceFile);
    }

    public static bool RangeStartPositionsAreOnSameLine(TextRange range1, TextRange range2, SourceFile sourceFile)
    {
        return PositionsAreOnSameLine(
            getStartPositionOfRange(range1, sourceFile, false /*includeComments*/),
            getStartPositionOfRange(range2, sourceFile, false /*includeComments*/),
            sourceFile);
    }

    internal static bool rangeEndPositionsAreOnSameLine(TextRange range1, TextRange range2, SourceFile sourceFile)
    {
        return PositionsAreOnSameLine(range1.End, range2.End, sourceFile);
    }

    internal static bool rangeStartIsOnSameLineAsRangeEnd(TextRange range1, TextRange range2, SourceFile sourceFile)
    {
        return PositionsAreOnSameLine(getStartPositionOfRange(range1, sourceFile, false /*includeComments*/), range2.End, sourceFile);
    }

    internal static bool rangeEndIsOnSameLineAsRangeStart(TextRange range1, TextRange range2, SourceFile sourceFile)
    {
        return PositionsAreOnSameLine(range1.End, getStartPositionOfRange(range2, sourceFile, false /*includeComments*/), sourceFile);
    }

    internal static int getStartPositionOfRange(TextRange r, SourceFile sourceFile, bool includeComments)
    {
        if (AstUtil.PositionIsSynthesized(r.Pos))
        {
            return -1;
        }
        return includeComments
            ? ScannerUtil.SkipTriviaEx(sourceFile.Text(), r.Pos, new SkipTriviaOptions { StopAtComments = true })
            : ScannerUtil.SkipTrivia(sourceFile.Text(), r.Pos); // no options object
    }

    public static bool PositionsAreOnSameLine(int pos1, int pos2, SourceFile sourceFile)
    {
        // PERF: Go always searches the line map, twice. Most positions are close together, with no line break in between.
        var text = sourceFile.Text();
        var (lower, upper) = pos1 < pos2 ? (pos1, pos2) : (pos2, pos1);
        if (!MeasureSwitch.NoLines && lower >= 0 && upper <= text.Length && upper - lower <= 64 && !text.AsSpan(lower, upper - lower).ContainsAny(StringUtil.LineBreaks))
        {
            return true;
        }
        return GetLinesBetweenPositions(sourceFile, pos1, pos2) == 0;
    }

    public static int GetLinesBetweenPositions(SourceFile sourceFile, int pos1, int pos2)
    {
        if (pos1 == pos2)
        {
            return 0;
        }
        var lineStarts = ScannerUtil.GetECMALineStarts(sourceFile);
        var lower = pos1 < pos2 ? pos1 : pos2;
        var isNegative = lower == pos2;
        var upper = isNegative ? pos1 : pos2;
        var lowerLine = ScannerUtil.ComputeLineOfPosition(lineStarts, lower);
        var upperLine = lowerLine + ScannerUtil.ComputeLineOfPosition(lineStarts.AsSpan(lowerLine), upper);
        if (isNegative)
        {
            return lowerLine - upperLine;
        }
        else
        {
            return upperLine - lowerLine;
        }
    }

    internal static int getLinesBetweenRangeEndAndRangeStart(TextRange range1, TextRange range2, SourceFile sourceFile, bool includeSecondRangeComments)
    {
        var range2Start = getStartPositionOfRange(range2, sourceFile, includeSecondRangeComments);
        return GetLinesBetweenPositions(sourceFile, range1.End, range2Start);
    }

    internal static int getLinesBetweenPositionAndPrecedingNonWhitespaceCharacter(int pos, int stopPos, SourceFile sourceFile, bool includeComments)
    {
        var startPos = ScannerUtil.SkipTriviaEx(sourceFile.Text(), pos, new SkipTriviaOptions { StopAtComments = includeComments });
        var prevPos = getPreviousNonWhitespacePosition(startPos, stopPos, sourceFile);
        return GetLinesBetweenPositions(sourceFile, prevPos >= 0 ? prevPos : stopPos, startPos);
    }

    internal static int getLinesBetweenPositionAndNextNonWhitespaceCharacter(int pos, int stopPos, SourceFile sourceFile, bool includeComments)
    {
        var nextPos = ScannerUtil.SkipTriviaEx(sourceFile.Text(), pos, new SkipTriviaOptions { StopAtComments = includeComments });
        return GetLinesBetweenPositions(sourceFile, pos, stopPos < nextPos ? stopPos : nextPos);
    }

    internal static int getPreviousNonWhitespacePosition(int pos, int stopPos, SourceFile sourceFile)
    {
        var text = sourceFile.Text();
        for (; pos >= stopPos; pos--)
        {
            // UTF16: Go tests each *byte* as a rune. The bytes of a multi-byte UTF-8 sequence are a lead byte
            // (U+00C2..U+00F4 as a rune: never whitespace) and continuation bytes (U+0080..U+00BF: whitespace only for
            // 0x85/0xA0), so Go always stops inside a non-ASCII character. The result is used only for line counting,
            // where any offset inside the character is on the same line, so a non-ASCII char is never whitespace here.
            int ch = text[pos];
            if (ch > 0x7F || !StringUtil.IsWhiteSpaceLike(ch))
            {
                return pos;
            }
        }
        return -1;
    }

    internal static bool siblingNodePositionsAreComparable(EmitContext emitContext, Node previousNode, Node nextNode)
    {
        if (nextNode.Pos() < previousNode.End())
        {
            return false;
        }

        previousNode = emitContext.MostOriginal(previousNode);
        nextNode = emitContext.MostOriginal(nextNode);
        var parent = previousNode.Parent;
        if (parent == null || parent != nextNode.Parent)
        {
            return false;
        }

        var parentNodeArray = getContainingNodeArray(previousNode);
        if (parentNodeArray != null)
        {
            var prevNodeIndex = indexOfNode(parentNodeArray.Nodes, previousNode);
            return prevNodeIndex >= 0 && indexOfNode(parentNodeArray.Nodes, nextNode) == prevNodeIndex + 1;
        }

        return false;
    }

    /// <summary>Go: <c>slices.Index(nodes, node)</c> (pointer equality).</summary>
    private static int indexOfNode(ReadOnlySpan<Node> nodes, Node node)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            if (ReferenceEquals(nodes[i], node))
            {
                return i;
            }
        }
        return -1;
    }

    internal static NodeList getContainingNodeArray(Node node)
    {
        var parent = node.Parent;
        if (parent == null)
        {
            return null;
        }

        switch (node.Kind)
        {
            case Kind.TypeParameter:
                if (AstUtil.IsFunctionLike(parent) || AstUtil.IsClassLike(parent) || AstUtil.IsInterfaceDeclaration(parent) || AstUtil.IsTypeOrJSTypeAliasDeclaration(parent))
                {
                    return parent.TypeParameterList();
                }
                else if (AstUtil.IsInferTypeNode(parent))
                {
                    // infer type nodes have no associated type parameter list
                }
                else
                {
                    throw new InvalidOperationException("Unexpected TypeParameter parent: " + ((int)parent.Kind).ToString(CultureInfo.InvariantCulture));
                }
                break;

            case Kind.Parameter:
                return node.Parent.FunctionLikeData().Parameters;
            case Kind.TemplateLiteralTypeSpan:
                return node.Parent.AsTemplateLiteralTypeNode().TemplateSpans;
            case Kind.TemplateSpan:
                return node.Parent.AsTemplateExpression().TemplateSpans;
            case Kind.Decorator:
                if (canHaveDecorators(node.Parent))
                {
                    var modifiers = node.Parent.Modifiers();
                    if (modifiers != null)
                    {
                        return modifiers;
                    }
                }
                return null;
            case Kind.HeritageClause:
                if (AstUtil.IsClassLike(node.Parent))
                {
                    return node.Parent.ClassLikeData().HeritageClauses;
                }
                else
                {
                    return node.Parent.AsInterfaceDeclaration().HeritageClauses;
                }
        }

        // TODO(rbuckton)
        // if ast.IsJSDocTag(node) {
        //     if ast.IsJSDocTypeLiteral(node.parent) {
        // 		return nil
        // 	 }
        // 	 return node.parent.tags
        // }

        switch (parent.Kind)
        {
            case Kind.TypeLiteral:
            case Kind.InterfaceDeclaration:
                if (AstUtil.IsTypeElement(node))
                {
                    return parent.MemberList();
                }
                break;
            case Kind.UnionType:
                return parent.AsUnionTypeNode().Types;
            case Kind.IntersectionType:
                return parent.AsIntersectionTypeNode().Types;
            case Kind.ArrayLiteralExpression:
            case Kind.TupleType:
            case Kind.NamedImports:
            case Kind.NamedExports:
                return parent.ElementList();
            case Kind.ObjectLiteralExpression:
            case Kind.JsxAttributes:
                return parent.PropertyList();
            case Kind.CallExpression:
            {
                var p = parent.AsCallExpression();
                if (AstUtil.IsTypeNode(node))
                {
                    return p.TypeArguments;
                }
                else if (node != p.Expression)
                {
                    return p.Arguments;
                }
                break;
            }
            case Kind.NewExpression:
            {
                var p = parent.AsNewExpression();
                if (AstUtil.IsTypeNode(node))
                {
                    return p.TypeArguments;
                }
                else if (node != p.Expression)
                {
                    return p.Arguments;
                }
                break;
            }
            case Kind.JsxElement:
            case Kind.JsxFragment:
                if (AstUtil.IsJsxChild(node))
                {
                    return parent.Children();
                }
                break;
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                if (AstUtil.IsTypeNode(node))
                {
                    return parent.TypeArgumentList();
                }
                break;
            case Kind.Block:
            case Kind.ModuleBlock:
            case Kind.CaseClause:
            case Kind.DefaultClause:
                return parent.StatementList();
            case Kind.CaseBlock:
                return parent.AsCaseBlock().Clauses;
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                if (AstUtil.IsClassElement(node))
                {
                    return parent.MemberList();
                }
                break;
            case Kind.EnumDeclaration:
                if (AstUtil.IsEnumMember(node))
                {
                    return parent.MemberList();
                }
                break;
            case Kind.SourceFile:
                if (AstUtil.IsStatement(node))
                {
                    return parent.StatementList();
                }
                break;
        }

        if (AstUtil.IsModifier(node))
        {
            var modifiers = parent.Modifiers();
            if (modifiers != null)
            {
                return modifiers;
            }
        }

        return null;
    }

    internal static bool canHaveDecorators(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
                return true;
        }
        return false;
    }

    internal static bool originalNodesHaveSameParent(EmitContext emitContext, Node nodeA, Node nodeB)
    {
        nodeA = emitContext.MostOriginal(nodeA);
        if (nodeA.Parent != null)
        {
            // For performance, do not call `MostOriginal` for `nodeB` if `nodeA` doesn't even
            // have a parent node.
            nodeB = emitContext.MostOriginal(nodeB);
            return nodeA.Parent == nodeB.Parent;
        }
        return false;
    }

    /// <summary>Go: <c>tryGetEnd(node interface{ End() int })</c>; node is a Node, NodeList or ModifierList (or null).</summary>
    internal static (int, bool) tryGetEnd(object node)
    {
        // avoid using reflect (via core.IsNil) for common cases
        switch (node)
        {
            case Node v:
                return (v.End(), true);
            case NodeList v: // also *ast.ModifierList
                return (v.End(), true);
            case TextRange v: // core.TextRange and *core.TextRange
                return (v.End, true);
            case null: // Go: a typed nil pointer
                return (0, false);
            default:
                throw new InvalidOperationException("unhandled type: " + node.GetType());
        }
    }

    internal static int greatestEnd(int end, params ReadOnlySpan<object> nodes)
    {
        for (var i = nodes.Length - 1; i >= 0; i--)
        {
            var (nodeEnd, ok) = tryGetEnd(nodes[i]);
            if (ok && end < nodeEnd)
            {
                end = nodeEnd;
            }
        }
        return end;
    }

    internal static Node skipSynthesizedParentheses(Node node)
    {
        while (node.Kind == Kind.ParenthesizedExpression && AstUtil.NodeIsSynthesized(node))
        {
            node = node.Expression();
        }
        return node;
    }

    internal static bool isNewExpressionWithoutArguments(Node node)
    {
        return node.Kind == Kind.NewExpression && node.ArgumentList() == null;
    }

    /// <summary>
    /// Determines whether the expression of a NewExpression would be emitted with an unparenthesized CallExpression at the
    /// start of its member chain, such as `C()` in `C().D`. Such an expression must be parenthesized when used as the
    /// expression of a NewExpression, since `new C().D()` would be parsed as `(new C()).D()` rather than `new (C().D)()`.
    /// </summary>
    internal static bool hasUnparenthesizedCallAtStartOfMemberChain(Node node)
    {
        while (true)
        {
            node = AstUtil.SkipPartiallyEmittedExpressions(node);
            if (AstUtil.GetExpressionPrecedence(node) < OperatorPrecedence.Member)
            {
                // Each expression in the member chain is emitted with member precedence, so this expression will already
                // be parenthesized, which ends the member chain.
                return false;
            }
            switch (node.Kind)
            {
                case Kind.CallExpression:
                    return true;
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                case Kind.ExpressionWithTypeArguments:
                    node = node.Expression();
                    break;
                case Kind.TaggedTemplateExpression:
                    node = node.AsTaggedTemplateExpression().Tag;
                    break;
                default:
                    return false;
            }
        }
    }

    internal static bool isBinaryOperation(Node node, Kind token)
    {
        node = AstUtil.SkipPartiallyEmittedExpressions(node);
        return node.Kind == Kind.BinaryExpression &&
            node.AsBinaryExpression().OperatorToken.Kind == token;
    }

    /// <summary>Reports whether a node was not produced by the parser, either because it has no
    /// source position or because a factory marked it as synthesized.</summary>
    internal static bool isSynthesizedForEmit(Node node)
    {
        return AstUtil.NodeIsSynthesized(node) || (node.Flags & NodeFlags.Synthesized) != 0;
    }

    internal static bool mixingBinaryOperatorsRequiresParentheses(Kind a, Kind b)
    {
        if (a == Kind.QuestionQuestionToken)
        {
            return b == Kind.AmpersandAmpersandToken || b == Kind.BarBarToken;
        }
        if (b == Kind.QuestionQuestionToken)
        {
            return a == Kind.AmpersandAmpersandToken || a == Kind.BarBarToken;
        }
        return false;
    }

    internal static bool isImmediatelyInvokedFunctionExpressionOrArrowFunction(Node node)
    {
        node = AstUtil.SkipPartiallyEmittedExpressions(node);
        if (!AstUtil.IsCallExpression(node))
        {
            return false;
        }
        node = AstUtil.SkipPartiallyEmittedExpressions(node.Expression());
        return AstUtil.IsFunctionExpression(node) || AstUtil.IsArrowFunction(node);
    }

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

    internal static bool isASCIIWordCharacter(int ch)
    {
        return StringUtil.IsASCIILetter(ch) || StringUtil.IsDigit(ch) || ch == '_';
    }

    internal static string makeIdentifierFromModuleName(string moduleName)
    {
        moduleName = TsPathUtil.GetBaseFileName(moduleName);
        var text = moduleName.AsSpan();
        var builder = rentEscapeBuffer();
        builder.EnsureCapacity(text.Length);
        var start = 0;
        var pos = 0;
        while (pos < text.Length)
        {
            // UTF16: Go walks the *bytes* of the UTF-8 string. An ASCII char is one byte; every byte of a non-ASCII
            // character fails isASCIIWordCharacter (and IsDigit at pos 0), so Go writes one '_' per UTF-8 byte and
            // copies none of it. Here a code point is visited once and writes as many '_' as it has UTF-8 bytes
            // (a lone surrogate is a 3-byte sentinel in Go strings).
            int ch = text[pos];
            if (ch < 0x80)
            {
                if (pos == 0 && StringUtil.IsDigit(ch))
                {
                    builder.Append('_');
                }
                else if (!isASCIIWordCharacter(ch))
                {
                    if (start < pos)
                    {
                        builder.Append(text[start..pos]);
                    }
                    builder.Append('_');
                    start = pos + 1;
                }
                pos++;
            }
            else
            {
                var codePoint = CharUtil.CodePointAt(text, pos, out var size);
                var utf8Len = CharUtil.Utf8Len(codePoint);
                if (utf8Len < 0)
                {
                    utf8Len = 3; // lone surrogate: Go's 3-byte surrogate sentinel
                }
                if (start < pos)
                {
                    builder.Append(text[start..pos]);
                }
                builder.Append('_', utf8Len);
                start = pos + size;
                pos += size;
            }
        }
        if (start < pos)
        {
            builder.Append(text[start..pos]);
        }
        return returnEscapeBuffer(builder);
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

    // The text-matching helpers below take spans (Go: string); positions are UTF-16 offsets and runes are code points.

    internal static void skipWhiteSpaceSingleLine(ReadOnlySpan<char> text, ref int pos)
    {
        while (pos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (!StringUtil.IsWhiteSpaceSingleLine(ch))
            {
                break;
            }
            pos += size;
        }
    }

    internal static bool matchWhiteSpaceSingleLine(ReadOnlySpan<char> text, ref int pos)
    {
        var startPos = pos;
        skipWhiteSpaceSingleLine(text, ref pos);
        return pos != startPos;
    }

    internal static bool matchRune(ReadOnlySpan<char> text, ref int pos, int expected)
    {
        var ch = CharUtil.CodePointAt(text, pos, out var size);
        if (ch == expected)
        {
            pos += size;
            return true;
        }
        return false;
    }

    internal static bool matchString(ReadOnlySpan<char> text, ref int pos, string expected)
    {
        var textPos = pos;
        var expectedPos = 0;
        while (expectedPos < expected.Length)
        {
            if (textPos >= text.Length)
            {
                return false;
            }

            var expectedRune = CharUtil.CodePointAt(expected, expectedPos, out var expectedSize);
            if (!matchRune(text, ref textPos, expectedRune))
            {
                return false;
            }

            expectedPos += expectedSize;
        }

        pos = textPos;
        return true;
    }

    internal static bool matchQuotedString(ReadOnlySpan<char> text, ref int pos)
    {
        var textPos = pos;
        int quoteChar;
        if (matchRune(text, ref textPos, '\''))
        {
            quoteChar = '\'';
        }
        else if (matchRune(text, ref textPos, '"'))
        {
            quoteChar = '"';
        }
        else
        {
            return false;
        }
        while (textPos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, textPos, out var size);
            textPos += size;
            if (ch == quoteChar)
            {
                pos = textPos;
                return true;
            }
        }
        return false;
    }

    // /// <reference path="..." />
    // /// <reference types="..." />
    // /// <reference lib="..." />
    // /// <reference no-default-lib="..." />
    // /// <amd-dependency path="..." />
    // /// <amd-module />
    public static bool IsRecognizedTripleSlashComment(string text, CommentRange commentRange)
    {
        if (commentRange.Kind == Kind.SingleLineCommentTrivia &&
            commentRange.TextRange.Len > 2 &&
            text[commentRange.Pos() + 1] == '/' &&
            text[commentRange.Pos() + 2] == '/')
        {
            var span = text.AsSpan(commentRange.Pos() + 3, commentRange.End() - (commentRange.Pos() + 3));
            var pos = 0;
            skipWhiteSpaceSingleLine(span, ref pos);
            if (!matchRune(span, ref pos, '<'))
            {
                return false;
            }
            if (matchString(span, ref pos, "reference"))
            {
                if (!matchWhiteSpaceSingleLine(span, ref pos))
                {
                    return false;
                }
                if (!matchString(span, ref pos, "path") &&
                    !matchString(span, ref pos, "types") &&
                    !matchString(span, ref pos, "lib") &&
                    !matchString(span, ref pos, "no-default-lib"))
                {
                    return false;
                }
                skipWhiteSpaceSingleLine(span, ref pos);
                if (!matchRune(span, ref pos, '='))
                {
                    return false;
                }
                skipWhiteSpaceSingleLine(span, ref pos);
                if (!matchQuotedString(span, ref pos))
                {
                    return false;
                }
            }
            else if (matchString(span, ref pos, "amd-dependency"))
            {
                if (!matchWhiteSpaceSingleLine(span, ref pos))
                {
                    return false;
                }
                if (!matchString(span, ref pos, "path"))
                {
                    return false;
                }
                skipWhiteSpaceSingleLine(span, ref pos);
                if (!matchRune(span, ref pos, '='))
                {
                    return false;
                }
                skipWhiteSpaceSingleLine(span, ref pos);
                if (!matchQuotedString(span, ref pos))
                {
                    return false;
                }
            }
            else if (matchString(span, ref pos, "amd-module"))
            {
                skipWhiteSpaceSingleLine(span, ref pos);
            }
            else
            {
                return false;
            }
            var index = span[pos..].IndexOf("/>", StringComparison.Ordinal);
            return index != -1;
        }

        return false;
    }

    internal static bool isJSDocLikeText(string text, CommentRange comment)
    {
        return comment.Kind == Kind.MultiLineCommentTrivia &&
            comment.TextRange.Len >= 5 &&
            text[comment.Pos() + 2] == '*' &&
            text[comment.Pos() + 3] != '/';
    }

    public static bool IsPinnedComment(string text, CommentRange comment)
    {
        return comment.Kind == Kind.MultiLineCommentTrivia &&
            comment.TextRange.Len > 5 &&
            text[comment.Pos() + 2] == '!';
    }

    internal static int calculateIndent(string text, int pos, int end)
    {
        var currentLineIndent = 0;
        var indentSize = GetDefaultIndentSize();
        while (pos < end)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (!StringUtil.IsWhiteSpaceSingleLine(ch))
            {
                break;
            }
            if (ch == '\t')
            {
                // Tabs = TabSize = indent size and go to next tabStop
                currentLineIndent += indentSize - (currentLineIndent % indentSize);
            }
            else
            {
                // Single space
                currentLineIndent++;
            }
            pos += size;
        }

        return currentLineIndent;
    }

    /// <summary>Go: <c>newLineCharacterCache(source sourcemap.Source) *lineCharacterCache</c>.</summary>
    internal static lineCharacterCache newLineCharacterCache(Source source)
    {
        return new lineCharacterCache
        {
            lineMap = source.ECMALineMap(),
            text = source.Text(),
        };
    }
}

// lineCharacterCache provides cached line/character lookups for a source file,
// optimized for monotonically increasing positions (e.g., during source map emit).
//
// When positions increase within the same line, only the delta between the last
// position and the new position needs to be scanned for UTF-16 code unit counts,
// turning what would be O(n²) into O(n) for long lines.
//
// Character offsets are measured in UTF-16 code units per the source map specification.
internal sealed class lineCharacterCache
{
    internal int[] lineMap; // Go: []core.TextPos
    internal string text;
    internal int cachedLine;
    internal int cachedPos;
    internal int cachedChar; // Go: core.UTF16Offset
    internal bool hasCached;

    // getLineAndCharacter returns the 0-based line number and UTF-16 code unit
    // offset from the start of that line for the given byte position.
    // UTF16: positions are UTF-16 offsets already, so core.UTF16Len(text[a:b]) is b - a; the incremental structure is
    // kept so the code lines up with Go.
    internal (int line, int character) getLineAndCharacter(int pos)
    {
        // PERF: Go always searches. Most positions are on the same line as the one before, or on the next.
        var line = cachedLine;
        if (MeasureSwitch.NoLines)
        {
            line = ScannerUtil.ComputeLineOfPosition(lineMap, pos);
        }
        else if (!hasCached || pos < lineMap[line] || line + 1 < lineMap.Length && pos >= lineMap[line + 1])
        {
            line = hasCached && line + 2 < lineMap.Length && pos >= lineMap[line + 1] && pos < lineMap[line + 2]
                ? line + 1
                : ScannerUtil.ComputeLineOfPosition(lineMap, pos);
        }
        var lineStart = lineMap[line];
        // When pos is beyond the source text (e.g., for error-recovery tokens like
        // missing closing braces), we can't slice past the text end. Compute the
        // UTF-16 length up to EOF and add the remaining byte offset arithmetically,
        // matching TypeScript's computeLineAndCharacterOfPosition which uses
        // arithmetic (position - lineStarts[lineNumber]) and handles this implicitly.
        var endPos = Math.Min(pos, text.Length);
        int character;
        if (hasCached && line == cachedLine && endPos >= cachedPos)
        {
            // Incremental: only count UTF-16 code units from the last cached position.
            character = cachedChar + (endPos - cachedPos);
        }
        else
        {
            // Full computation from line start.
            character = endPos - lineStart;
        }
        var cachedCharacter = character;
        character += pos - endPos;
        cachedLine = line;
        cachedPos = endPos;
        cachedChar = cachedCharacter;
        hasCached = true;
        return (line, character);
    }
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
