// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Text is UTF-16 (PORTING.md §2): Go's byte-at-a-time `char()` reads one UTF-16 code unit here, and
// `charAndSize()` decodes one code point (size 1 or 2 units). Every position is a UTF-16 offset.
#nullable disable
using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using static TsSharp.Scanning.ScannerUtil;

namespace TsSharp.Scanning;

internal enum IdentifierVariant
{
    Standard = 0,
    JSX = 1,
    RegExpGroupName = 2,
}

[Flags]
public enum EscapeSequenceScanningFlags
{
    String = 1 << 0,
    ReportErrors = 1 << 1,
    RegularExpression = 1 << 2,
    AnnexB = 1 << 3,
    AnyUnicodeMode = 1 << 4,
    AtomEscape = 1 << 5,
    ReportInvalidEscapeErrors = RegularExpression | ReportErrors,
    AllowExtendedUnicodeEscape = String | AnyUnicodeMode,
}

/// <summary>Go: <c>type ErrorCallback func(diagnostic *diagnostics.Message, start, length int, args ...any)</c>.</summary>
public delegate void ErrorCallback(Message diagnostic, int start, int length, params ReadOnlySpan<object> args);

/// <summary>
/// Go: <c>type ScannerState struct</c>. Everything speculation must save and restore, so <see cref="Scanner.Mark"/> and
/// <see cref="Scanner.Rewind"/> are plain struct copies.
/// </summary>
public struct ScannerState
{
    internal int pos; // Current position in text (and ending position of current token)
    internal int fullStartPos; // Starting position of current token including preceding whitespace
    internal int tokenStart; // Starting position of non-whitespace part of current token
    internal Kind token; // Kind of current token
    internal string tokenValue; // Parsed value of current token
    internal TokenFlags tokenFlags; // Flags for current token
    // Go: commentDirectives []ast.CommentDirective (a slice header). C#: the state holds the backing list and the
    // length; Rewind restores both and truncates the list (equivalent to restoring the slice header). SetText resets
    // the state, so it starts a new list and a state saved before it (Mark) still restores the old one.
    internal List<CommentDirective> commentDirectives;
    internal int commentDirectivesLen;
    internal int skipJSDocLeadingAsterisks; // Leading asterisks to skip when scanning types inside JSDoc. Should be 0 outside JSDoc
}

public sealed partial class Scanner
{
    internal string text;
    // C#-only: Go's len(s.text). Go narrows the scanner by re-slicing the text (parseJSDocComment does
    // SetText(text[:end-2])); C# keeps the string and narrows this length instead (see SetText(string, int)), so
    // every read that Go bounds by len(s.text) is bounded by textEnd (use Window()).
    internal int textEnd;
    internal int end;
    internal LanguageVariant languageVariant;
    internal ScriptTarget scriptTarget;
    internal ErrorCallback onError;
    internal bool skipTrivia;
    internal ScannerState st;

    private Dictionary<string, string> numberCache;
    private Dictionary<string, string> hexNumberCache;
    private Dictionary<string, string> hexDigitCache;

    // PERF: C#-only. Go token values are zero-copy substrings of the source; C# substrings allocate, so identifier
    // and string-literal values are interned (one allocation per distinct value, none for keywords).
    private StringInterner interner;
    private bool ownsInterner;
    private IdentifierTable identifiers; // in front of the interner while a whole file is parsed
    private IdentifierTable unusedIdentifiers;

    public Scanner()
    {
        skipTrivia = true;
    }

    /// <summary>Go: <c>NewScanner()</c>.</summary>
    public static Scanner NewScanner() => new();

    public void Reset()
    {
        numberCache?.Clear();
        hexNumberCache?.Clear();
        hexDigitCache?.Clear();
        text = null;
        textEnd = 0;
        end = 0;
        languageVariant = default;
        scriptTarget = default;
        onError = null;
        skipTrivia = true;
        st = default;
        if (ownsInterner)
        {
            interner.Clear();
            interner.Shared = null;
        }
        if (identifiers != null)
        {
            identifiers.Clear();
            unusedIdentifiers = identifiers;
            identifiers = null;
        }
    }

    /// <summary>
    /// C#-only: share a (per-thread or per-program) interner for token values. By default the scanner owns one and
    /// clears it on <see cref="Reset"/>.
    /// </summary>
    public void SetInterner(StringInterner value)
    {
        interner = value;
        ownsInterner = false;
    }

    /// <summary>C#-only: prepares for scanning a whole file of this length. Not worth it for a comment.</summary>
    internal void UseIdentifierTable(int textLength)
    {
        identifiers = unusedIdentifiers ?? new IdentifierTable();
        identifiers.Reset(textLength);
        unusedIdentifiers = null;
    }

    /// <summary>C#-only: files that are parsed at the same time share the strings of their token values.</summary>
    internal void ShareTokenValues()
    {
        if (interner == null || ownsInterner)
        {
            Interner.Shared = ConcurrentStringInterner.ForParsing();
        }
    }

    internal StringInterner Interner
    {
        get
        {
            if (interner == null)
            {
                interner = new StringInterner(256);
                ownsInterner = true;
            }
            return interner;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal string Intern(ReadOnlySpan<char> s) => Interner.Intern(s);

    public string Text() => text;

    public Kind Token() => st.token;

    public TokenFlags TokenFlags() => st.tokenFlags;

    public int TokenFullStart() => st.fullStartPos;

    public int TokenStart() => st.tokenStart;

    public int TokenEnd() => st.pos;

    public string TokenText() => text.Substring(st.tokenStart, st.pos - st.tokenStart);

    /// <summary>C#-only: the current token's text as a span (no allocation).</summary>
    public ReadOnlySpan<char> TokenTextSpan() => text.AsSpan(st.tokenStart, st.pos - st.tokenStart);

    public string TokenValue() => st.tokenValue;

    public TextRange TokenRange() => CoreUtil.NewTextRange(st.tokenStart, st.pos);

    /// <summary>
    /// Go returns the scanner's slice. C#: returns the list (null if none), which then belongs to the caller; the
    /// scanner starts a new list on the next directive.
    /// </summary>
    public List<CommentDirective> CommentDirectives()
    {
        var result = st.commentDirectives;
        if (result != null && result.Count != st.commentDirectivesLen)
        {
            result.RemoveRange(st.commentDirectivesLen, result.Count - st.commentDirectivesLen);
        }
        if (result != null && result.Count == 0)
        {
            return null;
        }
        return result;
    }

    public ScannerState Mark() => st;

    public void Rewind(ScannerState state)
    {
        st = state;
        var list = state.commentDirectives;
        if (list != null && list.Count > state.commentDirectivesLen)
        {
            list.RemoveRange(state.commentDirectivesLen, list.Count - state.commentDirectivesLen);
        }
    }

    public void ResetPos(int pos)
    {
        if (pos < 0)
        {
            throw new InvalidOperationException("Cannot reset token state to negative position");
        }
        st.pos = pos;
        st.fullStartPos = pos;
        st.tokenStart = pos;
    }

    public void ResetTokenState(int pos)
    {
        ResetPos(pos);
        st.token = Kind.Unknown;
        st.tokenValue = "";
        st.tokenFlags = Ast.TokenFlags.None;
    }

    public void SetSkipJSDocLeadingAsterisks(bool skip)
    {
        if (skip)
        {
            st.skipJSDocLeadingAsterisks += 1;
        }
        else
        {
            st.skipJSDocLeadingAsterisks += -1;
        }
    }

    public void SetSkipTrivia(bool skip) => skipTrivia = skip;

    public bool HasUnicodeEscape() => (st.tokenFlags & Ast.TokenFlags.UnicodeEscape) != 0;

    public bool HasExtendedUnicodeEscape() => (st.tokenFlags & Ast.TokenFlags.ExtendedUnicodeEscape) != 0;

    public bool HasPrecedingLineBreak() => (st.tokenFlags & Ast.TokenFlags.PrecedingLineBreak) != 0;

    public bool HasPrecedingJSDocComment() => (st.tokenFlags & Ast.TokenFlags.PrecedingJSDocComment) != 0;

    public bool HasPrecedingJSDocLeadingAsterisks() => (st.tokenFlags & Ast.TokenFlags.PrecedingJSDocLeadingAsterisks) != 0;

    public bool HasPrecedingJSDocWithDeprecatedTag() => (st.tokenFlags & Ast.TokenFlags.PrecedingJSDocWithDeprecated) != 0;

    public bool HasPrecedingJSDocWithSeeOrLink() => (st.tokenFlags & Ast.TokenFlags.PrecedingJSDocWithSeeOrLink) != 0;

    /// <summary>
    /// scanJSDocCommentForTags scans a JSDoc comment for @deprecated, @see, and @link tags,
    /// setting the appropriate token flags. Called during scanning when a JSDoc comment is detected.
    /// </summary>
    internal void scanJSDocCommentForTags(ReadOnlySpan<char> commentText)
    {
        while (true)
        {
            var i = commentText.IndexOf('@');
            if (i < 0)
            {
                return;
            }
            commentText = commentText[(i + 1)..];
            if ((st.tokenFlags & Ast.TokenFlags.PrecedingJSDocWithDeprecated) == 0 && hasJSDocTag(commentText, "deprecated"))
            {
                st.tokenFlags |= Ast.TokenFlags.PrecedingJSDocWithDeprecated;
            }
            if ((st.tokenFlags & Ast.TokenFlags.PrecedingJSDocWithSeeOrLink) == 0 && hasJSDocTag(commentText, "see", "link", "linkcode", "linkplain"))
            {
                st.tokenFlags |= Ast.TokenFlags.PrecedingJSDocWithSeeOrLink;
            }
            if ((st.tokenFlags & (Ast.TokenFlags.PrecedingJSDocWithDeprecated | Ast.TokenFlags.PrecedingJSDocWithSeeOrLink)) ==
                (Ast.TokenFlags.PrecedingJSDocWithDeprecated | Ast.TokenFlags.PrecedingJSDocWithSeeOrLink))
            {
                return;
            }
        }
    }

    /// <summary>
    /// hasJSDocTag reports whether text starts with one of the given tag names followed
    /// by a valid JSDoc tag terminator (whitespace, '}', '*', or end-of-string).
    /// </summary>
    internal static bool hasJSDocTag(ReadOnlySpan<char> text, params ReadOnlySpan<string> tags)
    {
        foreach (var tag in tags)
        {
            if (!text.StartsWith(tag, StringComparison.Ordinal))
            {
                continue;
            }
            if (text.Length == tag.Length)
            {
                return true;
            }
            var ch = text[tag.Length];
            if (ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r' || ch == '}' || ch == '*')
            {
                return true;
            }
        }
        return false;
    }

    public void SetText(string text) => SetText(text, text.Length);

    /// <summary>
    /// C#-only: Go's <c>SetText(text[:length])</c> without copying the prefix. The scanner sees only the first
    /// <paramref name="length"/> units of <paramref name="text"/>; positions stay those of the full text.
    /// </summary>
    // PERF: Go slices strings in O(1); a Substring per JSDoc comment would make JSDoc parsing quadratic.
    public void SetText(string text, int length)
    {
        this.text = text;
        textEnd = length;
        end = length;
        st = default;
    }

    /// <summary>C#-only: the text the scanner sees (Go's <c>s.text</c>), as a span.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ReadOnlySpan<char> Window() => text.AsSpan(0, textEnd);

    public void SetOnError(ErrorCallback errorCallback) => onError = errorCallback;

    public void SetLanguageVariant(LanguageVariant languageVariant) => this.languageVariant = languageVariant;

    public void SetScriptTarget(ScriptTarget scriptTarget) => this.scriptTarget = scriptTarget;

    internal ScriptTarget languageVersion()
    {
        if (scriptTarget == ScriptTarget.None)
        {
            return ScriptTarget.Latest;
        }
        return scriptTarget;
    }

    internal void error(Message diagnostic) => errorAt(diagnostic, st.pos, 0);

    internal void errorAt(Message diagnostic, int pos, int length, params ReadOnlySpan<object> args)
    {
        onError?.Invoke(diagnostic, pos, length, args);
    }

    /// <summary>
    /// Go: char(). Returns the code unit at the current position (or -1 at the end). Like Go (which reads one
    /// byte), it does not decode surrogate pairs; compare against <see cref="CharUtil.RuneSelf"/> before trusting it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int @char()
    {
        var p = st.pos;
        if (p < end)
        {
            return text[p];
        }
        return -1;
    }

    /// <summary>NOTE: this returns a code unit, like Go's byte at the offset.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int charAt(int offset)
    {
        var p = st.pos + offset;
        if (p < end)
        {
            return text[p];
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int charAndSize(out int size)
    {
        // Fast path: a single ASCII unit.
        var p = st.pos;
        if (p < end)
        {
            var c = text[p];
            if (c < CharUtil.RuneSelf)
            {
                size = 1;
                return c;
            }
        }
        // Like Go (utf8.DecodeRuneInString(s.text[s.pos:])) this decodes past `end` when end < len(text).
        return CharUtil.CodePointAt(Window(), p, out size);
    }

    // PERF: Go's isASCIIIdentifierPart [256]bool table + scanASCIIWhile(pred) loops become vectorized
    // IndexOfAnyExcept over SearchValues of the ASCII bytes the predicate accepts (a non-ASCII unit is never in the
    // set, so the scan stops there exactly like scanASCIIWhile's `b >= utf8.RuneSelf` check).
    private static readonly SearchValues<char> s_asciiIdentifierPart =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_$");

    private static readonly SearchValues<char> s_asciiWhitespaceAndLineBreaks = SearchValues.Create(" \t\n\v\f\r");

    private static readonly SearchValues<char> s_asciiExceptLineBreaks = SearchValues.Create(AsciiExcept("\n\r"));

    private static readonly SearchValues<char> s_asciiExceptStarAndLineBreaks = SearchValues.Create(AsciiExcept("*\n\r"));

    private static readonly SearchValues<char> s_asciiExceptTemplateSpecials = SearchValues.Create(AsciiExcept("`$\\\r"));

    private static readonly SearchValues<char> s_stringSlowPathChars = SearchValues.Create("\\\r\n");

    private static string AsciiExcept(string excluded)
    {
        var sb = new StringBuilder(128);
        for (var c = (char)0; c < 0x80; c++)
        {
            if (excluded.IndexOf(c) < 0)
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// scanASCIIWhile advances pos over the longest run of ASCII units in <paramref name="set"/>. It stops at
    /// end-of-text, the first non-ASCII unit, or the first unit not in the set.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void scanASCIIWhile(SearchValues<char> set)
    {
        var p = st.pos;
        if (p >= end)
        {
            return;
        }
        var span = text.AsSpan(p, end - p);
        var i = span.IndexOfAnyExcept(set);
        st.pos = i < 0 ? end : p + i;
    }

    public Kind Scan()
    {
        st.fullStartPos = st.pos;
        st.tokenFlags = Ast.TokenFlags.None;
        while (true)
        {
            var ch = @char();
            st.tokenStart = st.pos;

            switch (ch)
            {
                case '\t':
                case '\v':
                case '\f':
                case ' ':
                {
                    st.pos++;
                    if (skipTrivia)
                    {
                        continue;
                    }
                    while (true)
                    {
                        var c = charAndSize(out var size);
                        if (!StringUtil.IsWhiteSpaceSingleLine(c))
                        {
                            break;
                        }
                        st.pos += size;
                    }
                    st.token = Kind.WhitespaceTrivia;
                    break;
                }
                case '\n':
                case '\r':
                    st.tokenFlags |= Ast.TokenFlags.PrecedingLineBreak;
                    if (skipTrivia)
                    {
                        st.pos++;
                        scanASCIIWhile(s_asciiWhitespaceAndLineBreaks);
                        continue;
                    }
                    if (ch == '\r' && charAt(1) == '\n')
                    {
                        st.pos += 2;
                    }
                    else
                    {
                        st.pos++;
                    }
                    st.token = Kind.NewLineTrivia;
                    break;
                case '!':
                    if (charAt(1) == '=')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.ExclamationEqualsEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.ExclamationEqualsToken;
                        }
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.ExclamationToken;
                    }
                    break;
                case '"':
                case '\'':
                    st.tokenValue = scanString(false /*jsxAttributeString*/);
                    st.token = Kind.StringLiteral;
                    break;
                case '`':
                    st.token = scanTemplateAndSetTokenValue(false /*shouldEmitInvalidEscapeError*/);
                    break;
                case '%':
                    if (charAt(1) == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.PercentEqualsToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.PercentToken;
                    }
                    break;
                case '&':
                {
                    var next = charAt(1);
                    if (next == '&')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.AmpersandAmpersandEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.AmpersandAmpersandToken;
                        }
                    }
                    else if (next == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.AmpersandEqualsToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.AmpersandToken;
                    }
                    break;
                }
                case '(':
                    st.pos++;
                    st.token = Kind.OpenParenToken;
                    break;
                case ')':
                    st.pos++;
                    st.token = Kind.CloseParenToken;
                    break;
                case '*':
                {
                    var next = charAt(1);
                    if (next == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.AsteriskEqualsToken;
                    }
                    else if (next == '*')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.AsteriskAsteriskEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.AsteriskAsteriskToken;
                        }
                    }
                    else
                    {
                        st.pos++;
                        if (st.skipJSDocLeadingAsterisks != 0 &&
                            (st.tokenFlags & Ast.TokenFlags.PrecedingJSDocLeadingAsterisks) == 0 &&
                            (st.tokenFlags & Ast.TokenFlags.PrecedingLineBreak) != 0)
                        {
                            st.tokenFlags |= Ast.TokenFlags.PrecedingJSDocLeadingAsterisks;
                            continue;
                        }
                        st.token = Kind.AsteriskToken;
                    }
                    break;
                }
                case '+':
                {
                    var next = charAt(1);
                    if (next == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.PlusEqualsToken;
                    }
                    else if (next == '+')
                    {
                        st.pos += 2;
                        st.token = Kind.PlusPlusToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.PlusToken;
                    }
                    break;
                }
                case ',':
                    st.pos++;
                    st.token = Kind.CommaToken;
                    break;
                case '-':
                {
                    var next = charAt(1);
                    if (next == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.MinusEqualsToken;
                    }
                    else if (next == '-')
                    {
                        st.pos += 2;
                        st.token = Kind.MinusMinusToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.MinusToken;
                    }
                    break;
                }
                case '.':
                {
                    var next = charAt(1);
                    if (StringUtil.IsDigit(next))
                    {
                        st.token = scanNumber();
                    }
                    else if (next == '.' && charAt(2) == '.')
                    {
                        st.pos += 3;
                        st.token = Kind.DotDotDotToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.DotToken;
                    }
                    break;
                }
                case '/':
                    // Single-line comment
                    if (charAt(1) == '/')
                    {
                        st.pos += 2;

                        while (true)
                        {
                            scanASCIIWhile(s_asciiExceptLineBreaks);
                            var ch1 = charAndSize(out var size);
                            if (size == 0 || StringUtil.IsLineBreak(ch1))
                            {
                                break;
                            }
                            st.pos += size;
                        }

                        processCommentDirective(st.tokenStart, st.pos, false);

                        if (skipTrivia)
                        {
                            continue;
                        }
                        st.token = Kind.SingleLineCommentTrivia;
                        return st.token;
                    }
                    // Multi-line comment
                    if (charAt(1) == '*')
                    {
                        st.pos += 2;
                        var isJSDoc = @char() == '*' && charAt(1) != '/';

                        var commentClosed = false;
                        var lastLineStart = st.tokenStart;
                        while (true)
                        {
                            scanASCIIWhile(s_asciiExceptStarAndLineBreaks);
                            var ch1 = charAndSize(out var size);
                            if (size == 0)
                            {
                                break;
                            }

                            if (ch1 == '*' && charAt(1) == '/')
                            {
                                st.pos += 2;
                                commentClosed = true;
                                break;
                            }

                            st.pos += size;

                            if (StringUtil.IsLineBreak(ch1))
                            {
                                lastLineStart = st.pos;
                                st.tokenFlags |= Ast.TokenFlags.PrecedingLineBreak;
                            }
                        }

                        if (isJSDoc)
                        {
                            st.tokenFlags |= Ast.TokenFlags.PrecedingJSDocComment;
                            scanJSDocCommentForTags(text.AsSpan(st.tokenStart, st.pos - st.tokenStart));
                        }

                        processCommentDirective(lastLineStart, st.pos, true);

                        if (!commentClosed)
                        {
                            error(Diagnostics.Asterisk_Slash_expected);
                        }

                        if (skipTrivia)
                        {
                            continue;
                        }

                        if (!commentClosed)
                        {
                            st.tokenFlags |= Ast.TokenFlags.Unterminated;
                        }
                        st.token = Kind.MultiLineCommentTrivia;
                        return st.token;
                    }
                    if (charAt(1) == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.SlashEqualsToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.SlashToken;
                    }
                    break;
                case '0':
                    if (charAt(1) == 'X' || charAt(1) == 'x')
                    {
                        var start = st.pos;
                        st.pos += 2;
                        var digits = scanHexDigits(1, true, true);
                        if (digits == "")
                        {
                            error(Diagnostics.Hexadecimal_digit_expected);
                            digits = "0";
                        }
                        hexNumberCache ??= new Dictionary<string, string>();
                        if (hexNumberCache.TryGetValue(digits, out var cachedValue))
                        {
                            st.tokenValue = cachedValue;
                        }
                        else
                        {
                            var rawText = text.AsSpan(start, st.pos - start);
                            if (rawText.StartsWith("0x", StringComparison.Ordinal) && rawText[2..].SequenceEqual(digits))
                            {
                                st.tokenValue = rawText.ToString();
                            }
                            else
                            {
                                st.tokenValue = "0x" + digits;
                            }
                            hexNumberCache[digits] = st.tokenValue;
                        }
                        st.tokenFlags |= Ast.TokenFlags.HexSpecifier;
                        st.token = scanBigIntSuffix();
                        break;
                    }
                    if (charAt(1) == 'B' || charAt(1) == 'b')
                    {
                        st.pos += 2;
                        var digits = scanBinaryOrOctalDigits(2);
                        if (digits == "")
                        {
                            error(Diagnostics.Binary_digit_expected);
                            digits = "0";
                        }
                        st.tokenValue = "0b" + digits;
                        st.tokenFlags |= Ast.TokenFlags.BinarySpecifier;
                        st.token = scanBigIntSuffix();
                        break;
                    }
                    if (charAt(1) == 'O' || charAt(1) == 'o')
                    {
                        st.pos += 2;
                        var digits = scanBinaryOrOctalDigits(8);
                        if (digits == "")
                        {
                            error(Diagnostics.Octal_digit_expected);
                            digits = "0";
                        }
                        st.tokenValue = "0o" + digits;
                        st.tokenFlags |= Ast.TokenFlags.OctalSpecifier;
                        st.token = scanBigIntSuffix();
                        break;
                    }
                    goto case '1';
                case '1':
                case '2':
                case '3':
                case '4':
                case '5':
                case '6':
                case '7':
                case '8':
                case '9':
                    st.token = scanNumber();
                    break;
                case ':':
                    st.pos++;
                    st.token = Kind.ColonToken;
                    break;
                case ';':
                    st.pos++;
                    st.token = Kind.SemicolonToken;
                    break;
                case '<':
                    if (charAt(1) == '<' && isConflictMarkerTrivia(Window(), st.pos))
                    {
                        st.pos = scanConflictMarkerTrivia(Window(), st.pos, errorAt);
                        if (skipTrivia)
                        {
                            continue;
                        }
                        st.token = Kind.ConflictMarkerTrivia;
                        return st.token;
                    }
                    if (charAt(1) == '<')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.LessThanLessThanEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.LessThanLessThanToken;
                        }
                    }
                    else if (charAt(1) == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.LessThanEqualsToken;
                    }
                    else if (languageVariant == LanguageVariant.JSX && charAt(1) == '/' && charAt(2) != '*')
                    {
                        st.pos += 2;
                        st.token = Kind.LessThanSlashToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.LessThanToken;
                    }
                    break;
                case '=':
                    if (charAt(1) == '=' && isConflictMarkerTrivia(Window(), st.pos))
                    {
                        st.pos = scanConflictMarkerTrivia(Window(), st.pos, errorAt);
                        if (skipTrivia)
                        {
                            continue;
                        }
                        st.token = Kind.ConflictMarkerTrivia;
                        return st.token;
                    }
                    if (charAt(1) == '=')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.EqualsEqualsEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.EqualsEqualsToken;
                        }
                    }
                    else if (charAt(1) == '>')
                    {
                        st.pos += 2;
                        st.token = Kind.EqualsGreaterThanToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.EqualsToken;
                    }
                    break;
                case '>':
                    if (charAt(1) == '>' && isConflictMarkerTrivia(Window(), st.pos))
                    {
                        st.pos = scanConflictMarkerTrivia(Window(), st.pos, errorAt);
                        if (skipTrivia)
                        {
                            continue;
                        }
                        st.token = Kind.ConflictMarkerTrivia;
                        return st.token;
                    }
                    st.pos++;
                    st.token = Kind.GreaterThanToken;
                    break;
                case '?':
                    if (charAt(1) == '.' && !StringUtil.IsDigit(charAt(2)))
                    {
                        st.pos += 2;
                        st.token = Kind.QuestionDotToken;
                    }
                    else if (charAt(1) == '?')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.QuestionQuestionEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.QuestionQuestionToken;
                        }
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.QuestionToken;
                    }
                    break;
                case '[':
                    st.pos++;
                    st.token = Kind.OpenBracketToken;
                    break;
                case ']':
                    st.pos++;
                    st.token = Kind.CloseBracketToken;
                    break;
                case '^':
                    if (charAt(1) == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.CaretEqualsToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.CaretToken;
                    }
                    break;
                case '{':
                    st.pos++;
                    st.token = Kind.OpenBraceToken;
                    break;
                case '|':
                    if (charAt(1) == '|' && isConflictMarkerTrivia(Window(), st.pos))
                    {
                        st.pos = scanConflictMarkerTrivia(Window(), st.pos, errorAt);
                        if (skipTrivia)
                        {
                            continue;
                        }
                        st.token = Kind.ConflictMarkerTrivia;
                        return st.token;
                    }
                    if (charAt(1) == '|')
                    {
                        if (charAt(2) == '=')
                        {
                            st.pos += 3;
                            st.token = Kind.BarBarEqualsToken;
                        }
                        else
                        {
                            st.pos += 2;
                            st.token = Kind.BarBarToken;
                        }
                    }
                    else if (charAt(1) == '=')
                    {
                        st.pos += 2;
                        st.token = Kind.BarEqualsToken;
                    }
                    else
                    {
                        st.pos++;
                        st.token = Kind.BarToken;
                    }
                    break;
                case '}':
                    st.pos++;
                    st.token = Kind.CloseBraceToken;
                    break;
                case '~':
                    st.pos++;
                    st.token = Kind.TildeToken;
                    break;
                case '@':
                    st.pos++;
                    st.token = Kind.AtToken;
                    break;
                case '\\':
                    if (scanIdentifier(0, IdentifierVariant.Standard))
                    {
                        st.token = GetIdentifierToken(st.tokenValue);
                    }
                    else
                    {
                        scanInvalidCharacter();
                    }
                    break;
                case '#':
                    if (charAt(1) == '!')
                    {
                        if (st.pos == 0)
                        {
                            st.pos += 2;
                            for (var c = charAndSize(out var size); size > 0 && !StringUtil.IsLineBreak(c); c = charAndSize(out size))
                            {
                                st.pos += size;
                            }
                            continue;
                        }
                        errorAt(Diagnostics.X_can_only_be_used_at_the_start_of_a_file, st.pos, 2);
                        st.pos += 2;
                        st.token = Kind.Unknown;
                        break;
                    }
                    if (!scanIdentifier(1, IdentifierVariant.Standard))
                    {
                        errorAt(Diagnostics.Invalid_character, st.pos - 1, 1);
                        st.tokenValue = "#";
                    }
                    st.token = Kind.PrivateIdentifier;
                    break;
                default:
                {
                    if (ch < 0)
                    {
                        st.token = Kind.EndOfFile;
                        break;
                    }
                    if (scanShortIdentifier(ch))
                    {
                        break;
                    }
                    if (scanIdentifier(0, IdentifierVariant.Standard))
                    {
                        st.token = GetIdentifierToken(st.tokenValue);
                        break;
                    }
                    var cp = charAndSize(out var size);
                    if (cp == CharUtil.RuneError)
                    {
                        errorAt(Diagnostics.File_appears_to_be_binary, 0, 0);
                        st.pos = textEnd;
                        st.token = Kind.NonTextFileMarkerTrivia;
                        break;
                    }
                    if (StringUtil.IsWhiteSpaceSingleLine(cp))
                    {
                        st.pos += size;

                        // If we get here and it's not 0x0085 (nextLine), then we're handling non-ASCII whitespace.
                        // Handle skipTrivia like we do in the space case above.
                        if (cp == 0x0085 || skipTrivia)
                        {
                            continue;
                        }

                        while (true)
                        {
                            cp = charAndSize(out size);
                            if (!StringUtil.IsWhiteSpaceSingleLine(cp))
                            {
                                break;
                            }
                            st.pos += size;
                        }
                        st.token = Kind.WhitespaceTrivia;
                        return st.token;
                    }
                    if (StringUtil.IsLineBreak(cp))
                    {
                        st.tokenFlags |= Ast.TokenFlags.PrecedingLineBreak;
                        st.pos += size;
                        continue;
                    }
                    scanInvalidCharacter();
                    break;
                }
            }
            return st.token;
        }
    }

    internal void processCommentDirective(int start, int end, bool multiline)
    {
        var text = Window();
        // Skip starting slashes and whitespace
        var pos = start;
        if (multiline)
        {
            // Skip whitespace
            while (pos < end && (text[pos] == ' ' || text[pos] == '\t'))
            {
                pos++;
            }
            // Skip combinations of / and *
            while (pos < end && (text[pos] == '/' || text[pos] == '*'))
            {
                pos++;
            }
        }
        else
        {
            // Skip opening //
            pos += 2;
            // Skip another / if present
            while (pos < end && text[pos] == '/')
            {
                pos++;
            }
        }
        // Skip whitespace
        while (pos < end && (text[pos] == ' ' || text[pos] == '\t'))
        {
            pos++;
        }
        // Directive must start with '@'
        if (!(pos < end && text[pos] == '@'))
        {
            return;
        }
        pos++;
        CommentDirectiveKind kind;
        var rest = text[pos..];
        if (rest.StartsWith("ts-expect-error", StringComparison.Ordinal))
        {
            kind = CommentDirectiveKind.ExpectError;
        }
        else if (rest.StartsWith("ts-ignore", StringComparison.Ordinal))
        {
            kind = CommentDirectiveKind.Ignore;
        }
        else
        {
            return;
        }
        var list = st.commentDirectives ??= new List<CommentDirective>();
        if (list.Count > st.commentDirectivesLen)
        {
            list.RemoveRange(st.commentDirectivesLen, list.Count - st.commentDirectivesLen);
        }
        list.Add(new CommentDirective { Loc = CoreUtil.NewTextRange(start, end), Kind = kind });
        st.commentDirectivesLen++;
    }

    public Kind ReScanLessThanToken()
    {
        if (st.token == Kind.LessThanLessThanToken)
        {
            st.pos = st.tokenStart + 1;
            st.token = Kind.LessThanToken;
        }
        return st.token;
    }

    public Kind ReScanGreaterThanToken()
    {
        if (st.token == Kind.GreaterThanToken)
        {
            reScanGreaterThanTokenInner();
        }
        return st.token;
    }

    internal void reScanGreaterThanTokenInner()
    {
        st.pos = st.tokenStart + 1;
        if (@char() == '>')
        {
            if (charAt(1) == '>')
            {
                if (charAt(2) == '=')
                {
                    st.pos += 3;
                    st.token = Kind.GreaterThanGreaterThanGreaterThanEqualsToken;
                }
                else
                {
                    st.pos += 2;
                    st.token = Kind.GreaterThanGreaterThanGreaterThanToken;
                }
            }
            else if (charAt(1) == '=')
            {
                st.pos += 2;
                st.token = Kind.GreaterThanGreaterThanEqualsToken;
            }
            else
            {
                st.pos++;
                st.token = Kind.GreaterThanGreaterThanToken;
            }
        }
        else if (@char() == '=')
        {
            st.pos++;
            st.token = Kind.GreaterThanEqualsToken;
        }
    }

    public Kind ReScanTemplateToken(bool isTaggedTemplate)
    {
        st.pos = st.tokenStart;
        st.token = scanTemplateAndSetTokenValue(!isTaggedTemplate);
        return st.token;
    }

    public Kind ReScanAsteriskEqualsToken()
    {
        if (st.token != Kind.AsteriskEqualsToken)
        {
            throw new InvalidOperationException("'ReScanAsteriskEqualsToken' should only be called on a '*='");
        }
        st.pos = st.tokenStart + 1;
        st.token = Kind.EqualsToken;
        return st.token;
    }

    public Kind ReScanSlashToken() => ReScanSlashToken(false);

    public Kind ReScanSlashToken(bool reportErrors)
    {
        var shouldReportErrors = reportErrors;
        if (st.token == Kind.SlashToken || st.token == Kind.SlashEqualsToken)
        {
            var text = Window();
            // Quickly get to the end of regex such that we know the flags
            var startOfRegExpBody = st.tokenStart + 1;
            var p = startOfRegExpBody;
            var inEscape = false;
            var namedCaptureGroups = false;
            // Although nested character classes are allowed in Unicode Sets mode,
            // an unescaped slash is nevertheless invalid even in a character class in any Unicode mode.
            // This is indicated by Section 12.9.5 Regular Expression Literals of the specification,
            // where nested character classes are not considered at all. (A `[` RegularExpressionClassChar
            // does nothing in a RegularExpressionClass, and a `]` always closes the class.)
            // Additionally, parsing nested character classes will misinterpret regexes like `/[[]/`
            // as unterminated, consuming characters beyond the slash. (This even applies to `/[[]/v`,
            // which should be parsed as a well-terminated regex with an incomplete character class.)
            // Thus we must not handle nested character classes in the first pass.
            var inCharacterClass = false;
            while (true)
            {
                // If we reach the end of a file, or hit a newline, then this is an unterminated
                // regex. Report error and return what we have so far.
                if (p >= end)
                {
                    st.tokenFlags |= Ast.TokenFlags.Unterminated;
                    break;
                }
                int ch = text[p];
                // UTF16: Go applies IsLineBreak to single bytes, so U+2028 and U+2029 do not end the expression here.
                if (ch is '\n' or '\r')
                {
                    st.tokenFlags |= Ast.TokenFlags.Unterminated;
                    break;
                }
                else if (inEscape)
                {
                    // Parsing an escape character;
                    // reset the flag and just advance to the next char.
                    inEscape = false;
                }
                else if (ch == '/' && !inCharacterClass)
                {
                    // A slash within a character class is permissible,
                    // but in general it signals the end of the regexp literal.
                    break;
                }
                else if (ch == '[')
                {
                    inCharacterClass = true;
                }
                else if (ch == '\\')
                {
                    inEscape = true;
                }
                else if (ch == ']')
                {
                    inCharacterClass = false;
                }
                else if (!inCharacterClass && ch == '(' &&
                    p + 1 < end && text[p + 1] == '?' &&
                    p + 2 < end && text[p + 2] == '<' &&
                    (p + 3 >= end || (text[p + 3] != '=' && text[p + 3] != '!')))
                {
                    namedCaptureGroups = true;
                }
                p++;
            }

            var endOfRegExpBody = p;
            if ((st.tokenFlags & Ast.TokenFlags.Unterminated) != 0)
            {
                // Search for the nearest unbalanced bracket for better recovery. Since the expression is
                // invalid anyways, we take nested square brackets into consideration for the best guess.
                p = startOfRegExpBody;
                inEscape = false;
                var characterClassDepth = 0;
                var inDecimalQuantifier = false;
                var groupDepth = 0;
                while (p < endOfRegExpBody)
                {
                    int ch = text[p];
                    if (inEscape)
                    {
                        inEscape = false;
                    }
                    else if (ch == '\\')
                    {
                        inEscape = true;
                    }
                    else if (ch == '[')
                    {
                        characterClassDepth++;
                    }
                    else if (ch == ']' && characterClassDepth != 0)
                    {
                        characterClassDepth--;
                    }
                    else if (characterClassDepth == 0)
                    {
                        if (ch == '{')
                        {
                            inDecimalQuantifier = true;
                        }
                        else if (ch == '}' && inDecimalQuantifier)
                        {
                            inDecimalQuantifier = false;
                        }
                        else if (!inDecimalQuantifier)
                        {
                            if (ch == '(')
                            {
                                groupDepth++;
                            }
                            else if (ch == ')' && groupDepth != 0)
                            {
                                groupDepth--;
                            }
                            else if (ch == ')' || ch == ']' || ch == '}')
                            {
                                // We encountered an unbalanced bracket outside a character class. Treat this position as the end of regex.
                                break;
                            }
                        }
                    }
                    p++;
                }
                // Whitespaces and semicolons at the end are not likely to be part of the regex
                while (p > startOfRegExpBody)
                {
                    var ch = CharUtil.CodePointBefore(text, p, out var size);
                    if (StringUtil.IsWhiteSpaceLike(ch) || ch == ';')
                    {
                        p -= size;
                    }
                    else
                    {
                        break;
                    }
                }
                errorAt(Diagnostics.Unterminated_regular_expression_literal, st.tokenStart, p - st.tokenStart);
            }
            else
            {
                // Consume the slash character
                p++;
                var regExpFlags = RegularExpressionFlags.None;
                while (p < end)
                {
                    var ch = CharUtil.CodePointAt(text, p, out var size);
                    if (ch == CharUtil.RuneError || !IsIdentifierPart(ch))
                    {
                        break;
                    }
                    if (shouldReportErrors)
                    {
                        var flag = charCodeToRegExpFlag(ch);
                        if (flag == RegularExpressionFlags.None)
                        {
                            errorAt(Diagnostics.Unknown_regular_expression_flag, p, size);
                        }
                        else if ((regExpFlags & flag) != 0)
                        {
                            errorAt(Diagnostics.Duplicate_regular_expression_flag, p, size);
                        }
                        else if (((regExpFlags | flag) & RegularExpressionFlags.AnyUnicodeMode) == RegularExpressionFlags.AnyUnicodeMode)
                        {
                            errorAt(Diagnostics.The_Unicode_u_flag_and_the_Unicode_Sets_v_flag_cannot_be_set_simultaneously, p, size);
                        }
                        else
                        {
                            regExpFlags |= flag;
                            checkRegularExpressionFlagAvailability(flag, p, size);
                        }
                    }
                    p += size;
                }
                if (shouldReportErrors)
                {
                    st.pos = startOfRegExpBody;
                    var saveEnd = end;
                    var saveTokenPos = st.tokenStart;
                    var saveTokenFlags = st.tokenFlags;
                    end = endOfRegExpBody;
                    var parser = new RegExpParser(
                        this,
                        endOfRegExpBody,
                        regExpFlags,
                        (regExpFlags & RegularExpressionFlags.AnyUnicodeMode) != 0,
                        (regExpFlags & RegularExpressionFlags.UnicodeSets) != 0,
                        true,
                        namedCaptureGroups);
                    parser.run();
                    end = saveEnd;
                    st.pos = p;
                    st.tokenStart = saveTokenPos;
                    st.tokenFlags = saveTokenFlags;
                }
                else
                {
                    st.pos = p;
                }
            }

            st.pos = p;
            st.tokenValue = this.text.Substring(st.tokenStart, st.pos - st.tokenStart);
            st.token = Kind.RegularExpressionLiteral;
        }
        return st.token;
    }

    public Kind ReScanJsxToken(bool allowMultilineJsxText)
    {
        st.pos = st.fullStartPos;
        st.tokenStart = st.fullStartPos;
        st.token = ScanJsxTokenEx(allowMultilineJsxText);
        return st.token;
    }

    public Kind ReScanHashToken()
    {
        if (st.token == Kind.PrivateIdentifier)
        {
            st.pos = st.tokenStart + 1;
            st.token = Kind.HashToken;
        }
        return st.token;
    }

    public Kind ReScanQuestionToken()
    {
        if (st.token != Kind.QuestionQuestionToken)
        {
            throw new InvalidOperationException("'reScanQuestionToken' should only be called on a '??'");
        }
        st.pos = st.tokenStart + 1;
        st.token = Kind.QuestionToken;
        return st.token;
    }

    public Kind ScanJsxToken() => ScanJsxTokenEx(true /*allowMultilineJsxText*/);

    public Kind ScanJsxTokenEx(bool allowMultilineJsxText)
    {
        st.fullStartPos = st.pos;
        st.tokenStart = st.pos;
        var ch = @char();
        if (ch < 0)
        {
            st.token = Kind.EndOfFile;
        }
        else if (ch == '<')
        {
            if (charAt(1) == '/')
            {
                st.pos += 2;
                st.token = Kind.LessThanSlashToken;
            }
            else
            {
                st.pos++;
                st.token = Kind.LessThanToken;
            }
        }
        else if (ch == '{')
        {
            st.pos++;
            st.token = Kind.OpenBraceToken;
        }
        else
        {
            // First non-whitespace character on this line.
            var firstNonWhitespace = 0;
            // These initial values are special because the first line is:
            // firstNonWhitespace = 0 to indicate that we want leading whitespace
            while (true)
            {
                var c = charAndSize(out var size);
                if (size == 0 || c == '{')
                {
                    break;
                }
                if (c == '<')
                {
                    if (isConflictMarkerTrivia(Window(), st.pos))
                    {
                        st.pos = scanConflictMarkerTrivia(Window(), st.pos, errorAt);
                        st.token = Kind.ConflictMarkerTrivia;
                        return st.token;
                    }
                    break;
                }
                if (c == '>')
                {
                    errorAt(Diagnostics.Unexpected_token_Did_you_mean_or_gt, st.pos, 1);
                }
                else if (c == '}')
                {
                    errorAt(Diagnostics.Unexpected_token_Did_you_mean_or_rbrace, st.pos, 1);
                }
                // FirstNonWhitespace is 0, then we only see whitespaces so far. If we see a linebreak, we want to ignore that whitespaces.
                // i.e (- : whitespace)
                //      <div>----
                //      </div> becomes <div></div>
                //
                //      <div>----</div> becomes <div>----</div>
                if (StringUtil.IsLineBreak(c) && firstNonWhitespace == 0)
                {
                    firstNonWhitespace = -1;
                }
                else if (!allowMultilineJsxText && StringUtil.IsLineBreak(c) && firstNonWhitespace > 0)
                {
                    // Stop JsxText on each line during formatting. This allows the formatter to
                    // indent each line correctly.
                    break;
                }
                else if (!StringUtil.IsWhiteSpaceLike(c))
                {
                    firstNonWhitespace = st.pos;
                }
                st.pos += size;
            }
            st.tokenValue = text.Substring(st.fullStartPos, st.pos - st.fullStartPos);
            st.token = Kind.JsxText;
            if (firstNonWhitespace == -1)
            {
                st.token = Kind.JsxTextAllWhiteSpaces;
            }
        }
        return st.token;
    }

    /// <summary>Scans a JSX identifier; these differ from normal identifiers in that they allow dashes</summary>
    public Kind ScanJsxIdentifier()
    {
        // '#' is not a valid JSX identifier character, so a private identifier is left for the parser to report.
        if (st.token != Kind.PrivateIdentifier && tokenIsIdentifierOrKeyword(st.token))
        {
            // An identifier or keyword has already been parsed - check for a `-` or a single instance of `:` and then append it and
            // everything after it to the token
            // Do note that this means that `scanJsxIdentifier` effectively _mutates_ the visible token without advancing to a new token
            // Any caller should be expecting this behavior and should only read the pos or token value after calling it.
            // Here scanIdentifierParts is reused to ensure Unicode escapes are handled.
            var parts = scanIdentifierParts(IdentifierVariant.JSX);
            if (parts.Length != 0)
            {
                st.tokenValue = Intern(string.Concat(st.tokenValue, parts));
            }
            st.token = GetIdentifierToken(st.tokenValue);
        }
        return st.token;
    }

    public Kind ScanJsxAttributeValue()
    {
        st.fullStartPos = st.pos;
        // Skip whitespace between '=' and the value so tokenStart lands on the
        // opening quote, not on trivia.
        for (var c = charAndSize(out var size); size > 0 && StringUtil.IsWhiteSpaceLike(c); c = charAndSize(out size))
        {
            st.pos += size;
        }
        st.tokenStart = st.pos;
        switch (@char())
        {
            case '"':
            case '\'':
                st.tokenValue = scanString(true /*jsxAttributeString*/);
                st.token = Kind.StringLiteral;
                return st.token;
            default:
                // If this scans anything other than `{`, it's a parse error.
                return Scan();
        }
    }

    public Kind ReScanJsxAttributeValue()
    {
        st.pos = st.fullStartPos;
        st.tokenStart = st.fullStartPos;
        return ScanJsxAttributeValue();
    }

    /// <summary>In addition to the usual JSDoc ast.Kinds, can also return ast.KindJSDocCommentTextToken</summary>
    public Kind ScanJSDocCommentTextToken(bool inBackticks)
    {
        st.fullStartPos = st.pos;
        st.tokenFlags = Ast.TokenFlags.None;
        if (st.pos >= textEnd)
        {
            st.token = Kind.EndOfFile;
            return st.token;
        }
        st.tokenStart = st.pos;
        for (var ch = charAndSize(out var size); st.pos < textEnd && !StringUtil.IsLineBreak(ch) && ch != '`'; ch = charAndSize(out size))
        {
            if (!inBackticks)
            {
                if (ch == '{')
                {
                    break;
                }
                else if (ch == '@' && st.pos >= 0)
                {
                    // @ doesn't start a new tag inside ``, and elsewhere, only after whitespace and before identifier
                    var previous = CharUtil.CodePointBefore(Window(), st.pos, out _);
                    if (StringUtil.IsWhiteSpaceSingleLine(previous))
                    {
                        var next = CharUtil.CodePointAt(Window(), st.pos + size, out _);
                        if (IsIdentifierStart(next))
                        {
                            break;
                        }
                    }
                }
            }
            st.pos += size;
        }
        if (st.pos == st.tokenStart)
        {
            return ScanJSDocToken();
        }
        st.tokenValue = text.Substring(st.tokenStart, st.pos - st.tokenStart);
        st.token = Kind.JSDocCommentTextToken;
        return st.token;
    }

    /// <summary>
    /// Peek at the character at the current scanner position (expected to be right after '@')
    /// and return true if a JSDoc tag can follow. Identifier starts indicate a tag name.
    /// Whitespace, newlines, and EOF are also accepted to support incomplete tags for code completion.
    /// </summary>
    public bool CanFollowJSDocAt()
    {
        if (st.pos >= textEnd)
        {
            return true;
        }
        var ch = CharUtil.CodePointAt(Window(), st.pos, out _);
        return IsIdentifierStart(ch) || StringUtil.IsWhiteSpaceSingleLine(ch) || StringUtil.IsLineBreak(ch);
    }

    public Kind ScanJSDocToken()
    {
        st.fullStartPos = st.pos;
        st.tokenFlags = Ast.TokenFlags.None;
        if (st.pos >= textEnd)
        {
            st.token = Kind.EndOfFile;
            return st.token;
        }

        st.tokenStart = st.pos;
        var ch = charAndSize(out var size);
        st.pos += size;
        switch (ch)
        {
            case '\t':
            case '\v':
            case '\f':
            case ' ':
                for (var ch2 = charAndSize(out var size2); size2 > 0 && StringUtil.IsWhiteSpaceSingleLine(ch2); ch2 = charAndSize(out size2))
                {
                    st.pos += size2;
                }
                st.token = Kind.WhitespaceTrivia;
                return st.token;
            case '@':
                st.token = Kind.AtToken;
                return st.token;
            case '\r':
                if (@char() == '\n')
                {
                    st.pos++;
                }
                goto case '\n';
            case '\n':
                st.tokenFlags |= Ast.TokenFlags.PrecedingLineBreak;
                st.token = Kind.NewLineTrivia;
                return st.token;
            case '*':
                st.token = Kind.AsteriskToken;
                return st.token;
            case '{':
                st.token = Kind.OpenBraceToken;
                return st.token;
            case '}':
                st.token = Kind.CloseBraceToken;
                return st.token;
            case '[':
                st.token = Kind.OpenBracketToken;
                return st.token;
            case ']':
                st.token = Kind.CloseBracketToken;
                return st.token;
            case '(':
                st.token = Kind.OpenParenToken;
                return st.token;
            case ')':
                st.token = Kind.CloseParenToken;
                return st.token;
            case '<':
                st.token = Kind.LessThanToken;
                return st.token;
            case '>':
                st.token = Kind.GreaterThanToken;
                return st.token;
            case '=':
                st.token = Kind.EqualsToken;
                return st.token;
            case ',':
                st.token = Kind.CommaToken;
                return st.token;
            case '.':
                st.token = Kind.DotToken;
                return st.token;
            case '`':
                st.token = Kind.BacktickToken;
                return st.token;
            case '#':
                st.token = Kind.HashToken;
                return st.token;
        }

        st.pos = st.tokenStart;
        if (scanIdentifier(0, IdentifierVariant.JSX))
        {
            st.token = GetIdentifierToken(st.tokenValue);
            return st.token;
        }
        st.pos = st.tokenStart + size;
        st.token = Kind.Unknown;
        return st.token;
    }

    /// <summary>
    /// C#-only: scans an identifier or keyword of at most <see cref="IdentifierTable.MaxLength"/> ASCII characters with the table.
    /// False, with nothing changed, if it is something else, which <see cref="scanIdentifier"/> handles.
    /// </summary>
    private bool scanShortIdentifier(int ch)
    {
        var start = st.pos;
        if (identifiers == null || !(StringUtil.IsASCIILetter(ch) || ch == '_' || ch == '$') || start > textEnd - 16)
        {
            return false;
        }
        var rest = text.AsSpan(start, 16);
        var length = IdentifierTable.Match(rest, out var low, out var high);
        if (length > IdentifierTable.MaxLength || rest[length] is '\\' or >= (char)CharUtil.RuneSelf || start + length > end)
        {
            return false;
        }
        var (value, token) = identifiers.Find(low, high, out var slot);
        if (value == null)
        {
            token = Kind.Identifier;
            value = Intern(rest[..length]);
            identifiers.Add(slot, low, high, value, token);
        }
        st.pos = start + length;
        st.tokenValue = value;
        st.token = token;
        return true;
    }

    internal bool scanIdentifier(int prefixLength, IdentifierVariant variant)
    {
        var start = st.pos;
        st.pos += prefixLength;
        var identifierStart = st.pos;
        var ch = @char();
        // Fast path for simple ASCII identifiers
        if (variant != IdentifierVariant.JSX && (StringUtil.IsASCIILetter(ch) || ch == '_' || ch == '$'))
        {
            st.pos++;
            scanASCIIWhile(s_asciiIdentifierPart);
            ch = @char();
            if (ch < CharUtil.RuneSelf && ch != '\\')
            {
                st.tokenValue = identifierValue(text.AsSpan(start, st.pos - start));
                return true;
            }
            st.pos = identifierStart;
        }
        ch = charAndSize(out var size);
        if (IsIdentifierStart(ch))
        {
            var languageVariant = LanguageVariant.Standard;
            if (variant == IdentifierVariant.JSX)
            {
                languageVariant = LanguageVariant.JSX;
            }
            while (true)
            {
                st.pos += size;
                ch = charAndSize(out size);
                if (!IsIdentifierPartEx(ch, languageVariant))
                {
                    break;
                }
            }
            if (ch == '\\')
            {
                var head = text.AsSpan(start, st.pos - start);
                var parts = scanIdentifierParts(variant);
                st.tokenValue = parts.Length == 0 ? identifierValue(head) : Intern(string.Concat(head, parts));
            }
            else
            {
                st.tokenValue = identifierValue(text.AsSpan(start, st.pos - start));
            }
            return true;
        }
        if (ch == '\\')
        {
            var (escaped, ok) = scanIdentifierEscape(variant == IdentifierVariant.JSX ? s_isIdentifierPartJSXStart : s_isIdentifierStart, variant == IdentifierVariant.RegExpGroupName);
            if (ok)
            {
                var sb = new StringBuilder();
                sb.Append(text, start, identifierStart - start);
                CharUtil.AppendCodePoint(sb, escaped);
                sb.Append(scanIdentifierParts(variant));
                st.tokenValue = Intern(sb.ToString());
                return true;
            }
        }
        return false;
    }

    // Go passes IsIdentifierStart as a func value for both variants; there is only one predicate.
    private static readonly Func<int, bool> s_isIdentifierStart = IsIdentifierStart;
    private static readonly Func<int, bool> s_isIdentifierPartJSXStart = IsIdentifierStart;
    private static readonly Func<int, bool> s_isIdentifierPartStandard = static ch => IsIdentifierPartEx(ch, LanguageVariant.Standard);
    private static readonly Func<int, bool> s_isIdentifierPartJSX = static ch => IsIdentifierPartEx(ch, LanguageVariant.JSX);

    /// <summary>C#-only: keyword text is shared (no lookup or allocation); other identifiers are interned.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private string identifierValue(ReadOnlySpan<char> span)
    {
        var keyword = lookupKeywordText(span);
        if (keyword != null)
        {
            return keyword;
        }
        return Intern(span);
    }

    internal string scanIdentifierParts(IdentifierVariant variant)
    {
        StringBuilder sb = null;
        var start = st.pos;
        var languageVariant = LanguageVariant.Standard;
        if (variant == IdentifierVariant.JSX)
        {
            languageVariant = LanguageVariant.JSX;
        }
        while (true)
        {
            var ch = charAndSize(out var size);
            if (IsIdentifierPartEx(ch, languageVariant))
            {
                st.pos += size;
                continue;
            }
            if (ch == '\\')
            {
                var escapeStart = st.pos;
                var (escaped, ok) = scanIdentifierEscape(languageVariant == LanguageVariant.JSX ? s_isIdentifierPartJSX : s_isIdentifierPartStandard, variant == IdentifierVariant.RegExpGroupName);
                if (ok)
                {
                    sb ??= new StringBuilder();
                    sb.Append(text, start, escapeStart - start);
                    CharUtil.AppendCodePoint(sb, escaped);
                    start = st.pos;
                    continue;
                }
            }
            break;
        }
        if (sb == null)
        {
            return text.Substring(start, st.pos - start);
        }
        sb.Append(text, start, st.pos - start);
        return sb.ToString();
    }

    internal (int, bool) scanIdentifierEscape(Func<int, bool> isValid, bool allowSurrogatePairEscape)
    {
        var escaped = peekUnicodeEscape();
        if (escaped >= 0 && isValid(escaped))
        {
            return (scanUnicodeEscape(true), true);
        }
        if (allowSurrogatePairEscape && charAt(2) != '{' && StringUtil.IsHighSurrogate(escaped))
        {
            // Unlike normal identifiers, group names in regular expressions, whether in Unicode mode or not,
            // accept \u HexLeadSurrogate \u HexTrailSurrogate as part of RegExpIdentifierName.
            // See https://github.com/tc39/ecma262/pull/1869 for the change.
            var savedPos = st.pos;
            var savedTokenFlags = st.tokenFlags;
            scanUnicodeEscape(false);
            // scanLowSurrogateEscape also accepts the braced form used in string literals,
            // but RegExpIdentifierName does not allow it.
            if (charAt(2) != '{')
            {
                var (codePoint, ok) = scanLowSurrogateEscape(escaped);
                if (ok && isValid(codePoint))
                {
                    return (codePoint, true);
                }
            }
            st.pos = savedPos;
            st.tokenFlags = savedTokenFlags;
        }
        return (0, false);
    }

    internal string scanString(bool jsxAttributeString)
    {
        var quote = @char();
        if (quote == '\'')
        {
            st.tokenFlags |= Ast.TokenFlags.SingleQuote;
        }
        st.pos++;
        // Fast path for simple strings without escape sequences.
        var rest = Window()[st.pos..];
        var strLen = rest.IndexOf((char)quote);
        if (strLen == 0)
        {
            st.pos++;
            return "";
        }
        if (strLen > 0)
        {
            var str = rest[..strLen];
            if (jsxAttributeString || str.IndexOfAny(s_stringSlowPathChars) < 0)
            {
                st.pos += strLen + 1;
                return Intern(str);
            }
        }
        var sb = new ValueListBuilder<char>(stackalloc char[256]);
        try
        {
            var start = st.pos;
            while (true)
            {
                var ch = @char();
                if (ch < 0)
                {
                    sb.Append(text.AsSpan(start, st.pos - start));
                    st.tokenFlags |= Ast.TokenFlags.Unterminated;
                    error(Diagnostics.Unterminated_string_literal);
                    break;
                }
                if (ch == quote)
                {
                    sb.Append(text.AsSpan(start, st.pos - start));
                    st.pos++;
                    break;
                }
                if (ch == '\\' && !jsxAttributeString)
                {
                    sb.Append(text.AsSpan(start, st.pos - start));
                    sb.Append(scanEscapeSequence(EscapeSequenceScanningFlags.String | EscapeSequenceScanningFlags.ReportErrors));
                    start = st.pos;
                    continue;
                }
                if ((ch == '\n' || ch == '\r') && !jsxAttributeString)
                {
                    sb.Append(text.AsSpan(start, st.pos - start));
                    st.tokenFlags |= Ast.TokenFlags.Unterminated;
                    error(Diagnostics.Unterminated_string_literal);
                    break;
                }
                st.pos++;
            }
            return Intern(sb.AsSpan());
        }
        finally
        {
            sb.Dispose();
        }
    }

    internal Kind scanTemplateAndSetTokenValue(bool shouldEmitInvalidEscapeError)
    {
        var startedWithBacktick = @char() == '`';
        st.pos++;
        var start = st.pos;
        // Go: parts []string joined at the end; C#: one pooled character buffer.
        var parts = new ValueListBuilder<char>(stackalloc char[256]);
        try
        {
            Kind token;
            while (true)
            {
                scanASCIIWhile(s_asciiExceptTemplateSpecials);
                var ch = @char();
                if (ch < 0 || ch == '`')
                {
                    parts.Append(text.AsSpan(start, st.pos - start));
                    if (ch == '`')
                    {
                        st.pos++;
                    }
                    else
                    {
                        st.tokenFlags |= Ast.TokenFlags.Unterminated;
                        error(Diagnostics.Unterminated_template_literal);
                    }
                    token = startedWithBacktick ? Kind.NoSubstitutionTemplateLiteral : Kind.TemplateTail;
                    break;
                }
                if (ch == '$' && charAt(1) == '{')
                {
                    parts.Append(text.AsSpan(start, st.pos - start));
                    st.pos += 2;
                    token = startedWithBacktick ? Kind.TemplateHead : Kind.TemplateMiddle;
                    break;
                }
                if (ch == '\\')
                {
                    parts.Append(text.AsSpan(start, st.pos - start));
                    parts.Append(scanEscapeSequence(EscapeSequenceScanningFlags.String | (shouldEmitInvalidEscapeError ? EscapeSequenceScanningFlags.ReportErrors : 0)));
                    start = st.pos;
                    continue;
                }
                // Speculated ECMAScript 6 Spec 11.8.6.1:
                // <CR><LF> and <CR> LineTerminatorSequences are normalized to <LF> for Template Values
                if (ch == '\r')
                {
                    parts.Append(text.AsSpan(start, st.pos - start));
                    st.pos++;
                    if (@char() == '\n')
                    {
                        st.pos++;
                    }
                    parts.Append('\n');
                    start = st.pos;
                    continue;
                }
                st.pos++;
            }
            st.tokenValue = Intern(parts.AsSpan());
            return token;
        }
        finally
        {
            parts.Dispose();
        }
    }

    internal string scanEscapeSequence(EscapeSequenceScanningFlags flags)
    {
        var start = st.pos;
        st.pos++;
        var ch = @char();
        if (ch < 0)
        {
            error(Diagnostics.Unexpected_end_of_text);
            return "";
        }
        st.pos++;
        switch (ch)
        {
            case '0':
                // Although '0' preceding any digit is treated as LegacyOctalEscapeSequence,
                // '\08' should separately be interpreted as '\0' + '8'.
                if (!StringUtil.IsDigit(@char()))
                {
                    return "\0";
                }
                // '\01', '\011'
                goto case '1';
            case '1':
            case '2':
            case '3':
                // '\1', '\17', '\177'
                if (StringUtil.IsOctalDigit(@char()))
                {
                    st.pos++;
                }
                // '\17', '\177'
                goto case '4';
            case '4':
            case '5':
            case '6':
            case '7':
            {
                // '\4', '\47' but not '\477'
                if (StringUtil.IsOctalDigit(@char()))
                {
                    st.pos++;
                }
                // '\47'
                st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
                if ((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0)
                {
                    var code = parseIntRadix(text.AsSpan(start + 1, st.pos - start - 1), 8);
                    var hex = "\\x" + code.ToString("x2", CultureInfo.InvariantCulture);
                    if ((flags & EscapeSequenceScanningFlags.RegularExpression) != 0 && (flags & EscapeSequenceScanningFlags.AtomEscape) == 0 && ch != '0')
                    {
                        errorAt(Diagnostics.Octal_escape_sequences_and_backreferences_are_not_allowed_in_a_character_class_If_this_was_intended_as_an_escape_sequence_use_the_syntax_0_instead, start, st.pos - start, hex);
                    }
                    else
                    {
                        errorAt(Diagnostics.Octal_escape_sequences_are_not_allowed_Use_the_syntax_0, start, st.pos - start, hex);
                    }
                    return CharUtil.FromCodePoint((int)code);
                }
                return text.Substring(start, st.pos - start);
            }
            case '8':
            case '9':
                // the invalid '\8' and '\9'
                st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
                if ((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0)
                {
                    if ((flags & EscapeSequenceScanningFlags.RegularExpression) != 0 && (flags & EscapeSequenceScanningFlags.AtomEscape) == 0)
                    {
                        errorAt(Diagnostics.Decimal_escape_sequences_and_backreferences_are_not_allowed_in_a_character_class, start, st.pos - start);
                    }
                    else
                    {
                        errorAt(Diagnostics.Escape_sequence_0_is_not_allowed, start, st.pos - start, text.Substring(start, st.pos - start));
                    }
                    return CharUtil.FromCodePoint(ch);
                }
                return text.Substring(start, st.pos - start);
            case 'b':
                return "\b";
            case 't':
                return "\t";
            case 'n':
                return "\n";
            case 'v':
                return "\v";
            case 'f':
                return "\f";
            case 'r':
                return "\r";
            case '\'':
                return "'";
            case '"':
                return "\"";
            case 'u':
            {
                // '\uDDDD' and '\u{DDDDDD}'
                var extended = @char() == '{';
                st.pos -= 2;
                var codePoint = scanUnicodeEscape((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0);
                if (extended)
                {
                    if ((flags & EscapeSequenceScanningFlags.AllowExtendedUnicodeEscape) == 0)
                    {
                        st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
                        if ((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0)
                        {
                            errorAt(Diagnostics.Unicode_escape_sequences_are_only_available_when_the_Unicode_u_flag_or_the_Unicode_Sets_v_flag_is_set, start, st.pos - start);
                        }
                    }
                    if (codePoint < 0)
                    {
                        return text.Substring(start, st.pos - start);
                    }
                    // In string literals, a high surrogate \u{...} followed by a low
                    // surrogate escape forms a single code point, exactly as adjacent
                    // UTF-16 code units would in a JavaScript string.
                    if ((flags & EscapeSequenceScanningFlags.RegularExpression) == 0 && StringUtil.IsHighSurrogate(codePoint))
                    {
                        var (combined, ok) = scanLowSurrogateEscape(codePoint);
                        if (ok)
                        {
                            return CharUtil.FromCodePoint(combined);
                        }
                    }
                    return StringUtil.EncodeJSStringRune(codePoint);
                }
                if (codePoint < 0)
                {
                    return text.Substring(start, st.pos - start);
                }
                else if (StringUtil.IsHighSurrogate(codePoint))
                {
                    if ((flags & EscapeSequenceScanningFlags.RegularExpression) == 0)
                    {
                        // Combine \uHigh followed by any low surrogate escape (\uLow or
                        // \u{Low}) into a single code point in string literals, matching
                        // how adjacent UTF-16 code units pair in a JavaScript string.
                        var (combined, ok) = scanLowSurrogateEscape(codePoint);
                        if (ok)
                        {
                            return CharUtil.FromCodePoint(combined);
                        }
                    }
                    else if ((flags & EscapeSequenceScanningFlags.AnyUnicodeMode) != 0 &&
                        @char() == '\\' && charAt(1) == 'u' && charAt(2) != '{')
                    {
                        // In regex AnyUnicodeMode, combine \uHigh\uLow so scanClassRanges
                        // can compare the pair numerically. In non-unicode regex mode they
                        // are separate atoms, and extended \u{...} escapes never combine.
                        var savedPos = st.pos;
                        var nextCodePoint = scanUnicodeEscape((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0);
                        if (StringUtil.IsLowSurrogate(nextCodePoint))
                        {
                            return CharUtil.FromCodePoint(StringUtil.SurrogatePairToCodePoint(codePoint, nextCodePoint));
                        }
                        st.pos = savedPos;
                    }
                }
                // Lone surrogate: encode as CESU-8 so it survives losslessly. In a
                // non-unicode regex this also lets scanClassRanges compare it numerically.
                // (C#: a lone surrogate is simply that UTF-16 unit.)
                return StringUtil.EncodeJSStringRune(codePoint);
            }
            case 'x':
            {
                // '\xDD'
                for (; st.pos < start + 4; st.pos++)
                {
                    if (!StringUtil.IsHexDigit(@char()))
                    {
                        st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
                        if ((flags & EscapeSequenceScanningFlags.ReportInvalidEscapeErrors) != 0)
                        {
                            error(Diagnostics.Hexadecimal_digit_expected);
                        }
                        return text.Substring(start, st.pos - start);
                    }
                }
                st.tokenFlags |= Ast.TokenFlags.HexEscape;
                var escapedValue = parseIntRadix(text.AsSpan(start + 2, st.pos - start - 2), 16);
                return CharUtil.FromCodePoint((int)escapedValue);
            }
            case '\r':
                // when encountering a LineContinuation (i.e. a backslash and a line terminator sequence),
                // the line terminator is interpreted to be "the empty code unit sequence".
                if (@char() == '\n')
                {
                    st.pos++;
                }
                goto case '\n';
            case '\n':
                return "";
            default:
            {
                // ch was read as a single unit; for surrogate pairs,
                // we need to decode the full code point and advance past both units.
                if (ch >= CharUtil.RuneSelf)
                {
                    st.pos--; // back up past the single-unit advance
                    ch = CharUtil.CodePointAt(Window(), st.pos, out var size);
                    st.pos += size;
                }
                // LineContinuation: a backslash followed by a line terminator is "the empty code unit sequence".
                if (ch == '\u2028' || ch == '\u2029')
                {
                    return "";
                }
                if ((flags & EscapeSequenceScanningFlags.AnyUnicodeMode) != 0 || (flags & EscapeSequenceScanningFlags.RegularExpression) != 0 && (flags & EscapeSequenceScanningFlags.AnnexB) == 0 && IsIdentifierPart(ch))
                {
                    errorAt(Diagnostics.This_character_cannot_be_escaped_in_a_regular_expression, start, st.pos - start);
                }
                return CharUtil.FromCodePoint(ch);
            }
        }
    }

    /// <summary>Go: <c>strconv.ParseInt(s, base, 32)</c> on digits already validated by the caller (bitSize 32 saturates).</summary>
    private static long parseIntRadix(ReadOnlySpan<char> digits, int radix)
    {
        long value = 0;
        foreach (var c in digits)
        {
            int d = c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
            value = value * radix + d;
            if (value > int.MaxValue)
            {
                return int.MaxValue;
            }
        }
        return value;
    }

    /// <summary>Known to be at \u</summary>
    internal int scanUnicodeEscape(bool shouldEmitInvalidEscapeError)
    {
        st.pos += 2;
        var start = st.pos;
        var extended = @char() == '{';
        string hexDigits;
        if (extended)
        {
            st.pos++;
            hexDigits = scanHexDigits(1, true, false);
        }
        else
        {
            st.tokenFlags |= Ast.TokenFlags.UnicodeEscape;
            hexDigits = scanHexDigits(4, false, false);
        }
        if (hexDigits == "")
        {
            st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
            if (shouldEmitInvalidEscapeError)
            {
                error(Diagnostics.Hexadecimal_digit_expected);
            }
            return -1;
        }
        // Go: strconv.ParseInt(hexDigits, 16, 32) — out of range saturates to MaxInt32 (the error is ignored).
        var hexValue = parseIntRadix(hexDigits, 16);
        if (extended)
        {
            var isInvalidExtendedEscape = false;
            if (hexValue > 0x10FFFF)
            {
                if (shouldEmitInvalidEscapeError)
                {
                    errorAt(Diagnostics.An_extended_Unicode_escape_value_must_be_between_0x0_and_0x10FFFF_inclusive, start + 1, st.pos - start - 1);
                }
                isInvalidExtendedEscape = true;
            }
            if (st.pos >= end)
            {
                if (shouldEmitInvalidEscapeError)
                {
                    error(Diagnostics.Unexpected_end_of_text);
                }
                isInvalidExtendedEscape = true;
            }
            else if (@char() == '}')
            {
                st.pos++;
            }
            else
            {
                if (shouldEmitInvalidEscapeError)
                {
                    error(Diagnostics.Unterminated_Unicode_escape_sequence);
                }
                isInvalidExtendedEscape = true;
            }
            if (isInvalidExtendedEscape)
            {
                st.tokenFlags |= Ast.TokenFlags.ContainsInvalidEscape;
                return -1;
            }
            st.tokenFlags |= Ast.TokenFlags.ExtendedUnicodeEscape;
        }
        return (int)hexValue;
    }

    /// <summary>
    /// scanLowSurrogateEscape attempts to consume a low-surrogate Unicode escape
    /// (either '\uLow' or '\u{Low}') immediately following an already-scanned high
    /// surrogate and combine them into a single supplementary code point. This
    /// mirrors how adjacent UTF-16 code units form a surrogate pair in a JavaScript
    /// string, regardless of which escape syntax produced each half. On success it
    /// returns the combined code point and true; otherwise it restores the scanner
    /// position and returns false.
    /// </summary>
    internal (int, bool) scanLowSurrogateEscape(int high)
    {
        if (@char() != '\\' || charAt(1) != 'u')
        {
            return (0, false);
        }
        var savedPos = st.pos;
        var savedTokenFlags = st.tokenFlags;
        // Speculatively scan the escape with diagnostics suppressed: if it isn't a
        // low surrogate we rewind below, and the caller re-scans the same escape and
        // reports any error then, so reporting here would duplicate diagnostics.
        var low = scanUnicodeEscape(false);
        if (StringUtil.IsLowSurrogate(low))
        {
            return (StringUtil.SurrogatePairToCodePoint(high, low), true);
        }
        st.pos = savedPos;
        st.tokenFlags = savedTokenFlags;
        return (0, false);
    }

    /// <summary>
    /// Current character is known to be a backslash. Check for Unicode escape of the form '\uXXXX'
    /// or '\u{XXXXXX}' and return code point value if valid Unicode escape is found. Otherwise return -1.
    /// </summary>
    internal int peekUnicodeEscape()
    {
        if (charAt(1) == 'u')
        {
            var savePos = st.pos;
            var saveTokenFlags = st.tokenFlags;
            var codePoint = scanUnicodeEscape(false);
            st.pos = savePos;
            st.tokenFlags = saveTokenFlags;
            return codePoint;
        }
        return -1;
    }

    internal Kind scanNumber()
    {
        var start = st.pos;
        string fixedPart;
        if (@char() == '0')
        {
            st.pos++;
            if (@char() == '_')
            {
                st.tokenFlags |= Ast.TokenFlags.ContainsSeparator | Ast.TokenFlags.ContainsInvalidSeparator;
                errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos, 1);
                st.pos = start;
                fixedPart = scanNumberFragment();
            }
            else
            {
                var (digits, isOctal) = scanDigits();
                if (digits == "")
                {
                    fixedPart = "0";
                }
                else if (!isOctal)
                {
                    st.tokenFlags |= Ast.TokenFlags.ContainsLeadingZero;
                    fixedPart = digits;
                }
                else
                {
                    var val = parseOctalInt64(digits);
                    st.tokenValue = val.ToString(CultureInfo.InvariantCulture);
                    st.tokenFlags |= Ast.TokenFlags.Octal;
                    var withMinus = st.token == Kind.MinusToken;
                    var literal = (withMinus ? "-" : "") + "0o" + Convert.ToString(val, 8);
                    if (withMinus)
                    {
                        start--;
                    }
                    errorAt(Diagnostics.Octal_literals_are_not_allowed_Use_the_syntax_0, start, st.pos - start, literal);
                    return Kind.NumericLiteral;
                }
            }
        }
        else
        {
            fixedPart = scanNumberFragment();
        }
        var fixedPartEnd = st.pos;
        var fractionalPart = "";
        var exponentPreamble = "";
        var exponentPart = "";
        if (@char() == '.')
        {
            st.pos++;
            fractionalPart = scanNumberFragment();
        }
        var end = st.pos;
        if (@char() == 'E' || @char() == 'e')
        {
            st.pos++;
            st.tokenFlags |= Ast.TokenFlags.Scientific;
            if (@char() == '+' || @char() == '-')
            {
                st.pos++;
            }
            var startNumericPart = st.pos;
            exponentPart = scanNumberFragment();
            if (exponentPart == "")
            {
                error(Diagnostics.Digit_expected);
            }
            else
            {
                exponentPreamble = text.Substring(end, startNumericPart - end);
                end = st.pos;
            }
        }
        if ((st.tokenFlags & Ast.TokenFlags.ContainsSeparator) != 0)
        {
            st.tokenValue = fixedPart;
            if (fractionalPart != "")
            {
                st.tokenValue += "." + fractionalPart;
            }
            if (exponentPart != "")
            {
                st.tokenValue += exponentPreamble + exponentPart;
            }
        }
        else
        {
            st.tokenValue = text.Substring(start, end - start);
        }
        if ((st.tokenFlags & Ast.TokenFlags.ContainsLeadingZero) != 0)
        {
            errorAt(Diagnostics.Decimals_with_leading_zeros_are_not_allowed, start, st.pos - start);
            st.tokenValue = JsNumUtil.FromString(st.tokenValue).String();
            return Kind.NumericLiteral;
        }
        Kind result;
        if (fixedPartEnd == st.pos)
        {
            result = scanBigIntSuffix();
        }
        else
        {
            st.tokenValue = JsNumUtil.FromString(st.tokenValue).String();
            result = Kind.NumericLiteral;
        }
        var ch = charAndSize(out _);
        if (IsIdentifierStart(ch))
        {
            var idStart = st.pos;
            var id = scanIdentifierParts(IdentifierVariant.Standard);
            // UTF16: Go `len(id) == 1` counts bytes; with text[idStart] == 'n' both mean "id is exactly `n`".
            if (result != Kind.BigIntLiteral && id.Length == 1 && text[idStart] == 'n')
            {
                if ((st.tokenFlags & Ast.TokenFlags.Scientific) != 0)
                {
                    errorAt(Diagnostics.A_bigint_literal_cannot_use_exponential_notation, start, st.pos - start);
                    return result;
                }
                if (fixedPartEnd < idStart)
                {
                    errorAt(Diagnostics.A_bigint_literal_must_be_an_integer, start, st.pos - start);
                    return result;
                }
            }
            errorAt(Diagnostics.An_identifier_or_keyword_cannot_immediately_follow_a_numeric_literal, idStart, st.pos - idStart);
            st.pos = idStart;
        }
        return result;
    }

    /// <summary>Go: <c>strconv.ParseInt(digits, 8, 64)</c> (saturating at MaxInt64 like Go on overflow).</summary>
    private static long parseOctalInt64(string digits)
    {
        ulong value = 0;
        foreach (var c in digits)
        {
            if (value > (ulong)long.MaxValue >> 3)
            {
                return long.MaxValue;
            }
            value = value * 8 + (ulong)(c - '0');
            if (value > long.MaxValue)
            {
                return long.MaxValue;
            }
        }
        return (long)value;
    }

    internal string scanNumberFragment()
    {
        var start = st.pos;
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        StringBuilder result = null;
        while (true)
        {
            var before = st.pos;
            scanDecimalDigitRun();
            if (st.pos > before)
            {
                allowSeparator = true;
                isPreviousTokenSeparator = false;
            }
            var ch = @char();
            if (ch == '_')
            {
                st.tokenFlags |= Ast.TokenFlags.ContainsSeparator;
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                    result ??= new StringBuilder();
                    result.Append(text, start, st.pos - start);
                }
                else
                {
                    st.tokenFlags |= Ast.TokenFlags.ContainsInvalidSeparator;
                    if (isPreviousTokenSeparator)
                    {
                        errorAt(Diagnostics.Multiple_consecutive_numeric_separators_are_not_permitted, st.pos, 1);
                    }
                    else
                    {
                        errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos, 1);
                    }
                }
                st.pos++;
                start = st.pos;
                continue;
            }
            break;
        }
        if (isPreviousTokenSeparator)
        {
            st.tokenFlags |= Ast.TokenFlags.ContainsInvalidSeparator;
            errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos - 1, 1);
        }
        if (result == null || result.Length == 0)
        {
            return text.Substring(start, st.pos - start);
        }
        result.Append(text, start, st.pos - start);
        return result.ToString();
    }

    /// <summary>Go: <c>s.scanASCIIWhile(func(b byte) bool { return b &gt;= '0' &amp;&amp; b &lt;= '9' })</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void scanDecimalDigitRun()
    {
        var p = st.pos;
        if (p >= end)
        {
            return;
        }
        var i = text.AsSpan(p, end - p).IndexOfAnyExceptInRange('0', '9');
        st.pos = i < 0 ? end : p + i;
    }

    internal (string, bool) scanDigits()
    {
        var start = st.pos;
        var isOctal = true;
        while (StringUtil.IsDigit(@char()))
        {
            if (!StringUtil.IsOctalDigit(@char()))
            {
                isOctal = false;
            }
            st.pos++;
        }
        return (text.Substring(start, st.pos - start), isOctal);
    }

    internal string scanHexDigits(int minCount, bool scanAsManyAsPossible, bool canHaveSeparators)
    {
        var digitCount = 0;
        var start = st.pos;
        var allowSeparator = false;
        var isPreviousTokenSeparator = false;
        while (digitCount < minCount || scanAsManyAsPossible)
        {
            var ch = @char();
            if (StringUtil.IsHexDigit(ch))
            {
                allowSeparator = canHaveSeparators;
                isPreviousTokenSeparator = false;
                digitCount++;
            }
            else if (canHaveSeparators && ch == '_')
            {
                st.tokenFlags |= Ast.TokenFlags.ContainsSeparator;
                if (allowSeparator)
                {
                    allowSeparator = false;
                    isPreviousTokenSeparator = true;
                }
                else if (isPreviousTokenSeparator)
                {
                    errorAt(Diagnostics.Multiple_consecutive_numeric_separators_are_not_permitted, st.pos, 1);
                }
                else
                {
                    errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos, 1);
                }
            }
            else
            {
                break;
            }
            st.pos++;
        }
        if (isPreviousTokenSeparator)
        {
            errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos - 1, 1);
        }
        if (digitCount < minCount)
        {
            return "";
        }
        var digitsSpan = text.AsSpan(start, st.pos - start);
        hexDigitCache ??= new Dictionary<string, string>();
        var lookup = hexDigitCache.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(digitsSpan, out var cached))
        {
            return cached;
        }
        var original = digitsSpan.ToString();
        var digits = original;
        if ((st.tokenFlags & Ast.TokenFlags.ContainsSeparator) != 0)
        {
            digits = digits.Replace("_", "", StringComparison.Ordinal);
        }
        digits = asciiToLower(digits); // standardize hex literals to lowercase
        hexDigitCache[original] = digits;
        return digits;
    }

    private static string asciiToLower(string s)
    {
        // Go: strings.ToLower on hex digits and '_' (ASCII only).
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (var j = 0; j < src.Length; j++)
                    {
                        var c = src[j];
                        span[j] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                    }
                });
            }
        }
        return s;
    }

    internal string scanBinaryOrOctalDigits(int @base)
    {
        var sb = new ValueListBuilder<char>(stackalloc char[64]);
        try
        {
            var allowSeparator = false;
            var isPreviousTokenSeparator = false;
            while (true)
            {
                var ch = @char();
                if (StringUtil.IsDigit(ch) && ch - '0' < @base)
                {
                    sb.Append((char)ch);
                    allowSeparator = true;
                    isPreviousTokenSeparator = false;
                }
                else if (ch == '_')
                {
                    st.tokenFlags |= Ast.TokenFlags.ContainsSeparator;
                    if (allowSeparator)
                    {
                        allowSeparator = false;
                        isPreviousTokenSeparator = true;
                    }
                    else if (isPreviousTokenSeparator)
                    {
                        errorAt(Diagnostics.Multiple_consecutive_numeric_separators_are_not_permitted, st.pos, 1);
                    }
                    else
                    {
                        errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos, 1);
                    }
                }
                else
                {
                    break;
                }
                st.pos++;
            }
            if (isPreviousTokenSeparator)
            {
                errorAt(Diagnostics.Numeric_separators_are_not_allowed_here, st.pos - 1, 1);
            }
            return sb.Length == 0 ? "" : sb.AsSpan().ToString();
        }
        finally
        {
            sb.Dispose();
        }
    }

    internal Kind scanBigIntSuffix()
    {
        if (@char() == 'n')
        {
            st.tokenValue += "n";
            if ((st.tokenFlags & Ast.TokenFlags.BinaryOrOctalSpecifier) != 0)
            {
                st.tokenValue = JsNumUtil.ParsePseudoBigInt(st.tokenValue) + "n";
            }
            st.pos++;
            return Kind.BigIntLiteral;
        }
        numberCache ??= new Dictionary<string, string>();
        if (numberCache.TryGetValue(st.tokenValue, out var cached))
        {
            st.tokenValue = cached;
        }
        else
        {
            var tokenValue = JsNumUtil.FromString(st.tokenValue).String();
            if (tokenValue == st.tokenValue)
            {
                tokenValue = st.tokenValue;
            }
            numberCache[st.tokenValue] = tokenValue;
            st.tokenValue = tokenValue;
        }
        return Kind.NumericLiteral;
    }

    internal void scanInvalidCharacter()
    {
        charAndSize(out var size);
        errorAt(Diagnostics.Invalid_character, st.pos, size);
        st.pos += size;
        st.token = Kind.Unknown;
    }
}
