// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner.go (package-level functions and tables)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;

namespace TsSharp.Scanning;

/// <summary>Package-level functions of Go's <c>scanner</c> package.</summary>
public static partial class ScannerUtil
{
    // Go: map literal; C# keeps the literal's order (Go map iteration order is random and never reaches output).
    private static readonly (string text, Kind kind)[] s_textToKeywordEntries =
    [
        ("abstract", Kind.AbstractKeyword),
        ("accessor", Kind.AccessorKeyword),
        ("any", Kind.AnyKeyword),
        ("as", Kind.AsKeyword),
        ("asserts", Kind.AssertsKeyword),
        ("assert", Kind.AssertKeyword),
        ("bigint", Kind.BigIntKeyword),
        ("boolean", Kind.BooleanKeyword),
        ("break", Kind.BreakKeyword),
        ("case", Kind.CaseKeyword),
        ("catch", Kind.CatchKeyword),
        ("class", Kind.ClassKeyword),
        ("continue", Kind.ContinueKeyword),
        ("const", Kind.ConstKeyword),
        ("constructor", Kind.ConstructorKeyword),
        ("debugger", Kind.DebuggerKeyword),
        ("declare", Kind.DeclareKeyword),
        ("default", Kind.DefaultKeyword),
        ("defer", Kind.DeferKeyword),
        ("delete", Kind.DeleteKeyword),
        ("do", Kind.DoKeyword),
        ("else", Kind.ElseKeyword),
        ("enum", Kind.EnumKeyword),
        ("export", Kind.ExportKeyword),
        ("extends", Kind.ExtendsKeyword),
        ("false", Kind.FalseKeyword),
        ("finally", Kind.FinallyKeyword),
        ("for", Kind.ForKeyword),
        ("from", Kind.FromKeyword),
        ("function", Kind.FunctionKeyword),
        ("get", Kind.GetKeyword),
        ("if", Kind.IfKeyword),
        ("implements", Kind.ImplementsKeyword),
        ("import", Kind.ImportKeyword),
        ("in", Kind.InKeyword),
        ("infer", Kind.InferKeyword),
        ("instanceof", Kind.InstanceOfKeyword),
        ("interface", Kind.InterfaceKeyword),
        ("intrinsic", Kind.IntrinsicKeyword),
        ("is", Kind.IsKeyword),
        ("keyof", Kind.KeyOfKeyword),
        ("let", Kind.LetKeyword),
        ("module", Kind.ModuleKeyword),
        ("namespace", Kind.NamespaceKeyword),
        ("never", Kind.NeverKeyword),
        ("new", Kind.NewKeyword),
        ("null", Kind.NullKeyword),
        ("number", Kind.NumberKeyword),
        ("object", Kind.ObjectKeyword),
        ("package", Kind.PackageKeyword),
        ("private", Kind.PrivateKeyword),
        ("protected", Kind.ProtectedKeyword),
        ("public", Kind.PublicKeyword),
        ("override", Kind.OverrideKeyword),
        ("out", Kind.OutKeyword),
        ("readonly", Kind.ReadonlyKeyword),
        ("require", Kind.RequireKeyword),
        ("global", Kind.GlobalKeyword),
        ("return", Kind.ReturnKeyword),
        ("satisfies", Kind.SatisfiesKeyword),
        ("set", Kind.SetKeyword),
        ("source", Kind.SourceKeyword),
        ("static", Kind.StaticKeyword),
        ("string", Kind.StringKeyword),
        ("super", Kind.SuperKeyword),
        ("switch", Kind.SwitchKeyword),
        ("symbol", Kind.SymbolKeyword),
        ("this", Kind.ThisKeyword),
        ("throw", Kind.ThrowKeyword),
        ("true", Kind.TrueKeyword),
        ("try", Kind.TryKeyword),
        ("type", Kind.TypeKeyword),
        ("typeof", Kind.TypeOfKeyword),
        ("undefined", Kind.UndefinedKeyword),
        ("unique", Kind.UniqueKeyword),
        ("unknown", Kind.UnknownKeyword),
        ("using", Kind.UsingKeyword),
        ("var", Kind.VarKeyword),
        ("void", Kind.VoidKeyword),
        ("while", Kind.WhileKeyword),
        ("with", Kind.WithKeyword),
        ("yield", Kind.YieldKeyword),
        ("async", Kind.AsyncKeyword),
        ("await", Kind.AwaitKeyword),
        ("of", Kind.OfKeyword),
    ];

    internal const int minKeywordLength = 2;
    internal const int maxKeywordLength = 11;

    private struct keywordEntry
    {
        public string text;
        public Kind kind;
    }

    // keywordHashMultiplier gives keywordHash no collisions over textToKeyword. If the keyword set changes,
    // search odd multipliers upwards from 0x9E3779B1 for a new one.
    internal const uint keywordHashMultiplier = 0x9E6867BF;

    // keywordTable is a perfect hash of textToKeyword, indexed by keywordHash, so a lookup is one hash plus one comparison.
    private static readonly keywordEntry[] keywordTable = buildKeywordTable();

    private static keywordEntry[] buildKeywordTable()
    {
        var table = new keywordEntry[256];
        foreach (var (text, kind) in s_textToKeywordEntries)
        {
            if (text.Length < minKeywordLength || text.Length > maxKeywordLength || text[0] < 'a' || text[0] > 'z')
            {
                throw new InvalidOperationException("keyword " + text + " is outside the bounds checked by lookupKeyword");
            }
            ref var entry = ref table[keywordHash(text, keywordHashMultiplier)];
            if (entry.text != null)
            {
                throw new InvalidOperationException("keywordHashMultiplier collides on " + entry.text + " and " + text);
            }
            entry = new keywordEntry { text = text, kind = kind };
        }
        return table;
    }

    /// <summary>keywordHash requires len(s) &gt;= 2. (Units are truncated to bytes like Go's s[i].)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte keywordHash(ReadOnlySpan<char> s, uint multiplier)
    {
        var x = (uint)s.Length | (uint)(byte)s[0] << 8 | (uint)(byte)s[1] << 16 | (uint)(byte)s[^1] << 24;
        return (byte)((x * multiplier) >> 24);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Kind lookupKeyword(ReadOnlySpan<char> str)
    {
        if (str.Length >= minKeywordLength && str.Length <= maxKeywordLength && str[0] >= 'a' && str[0] <= 'z')
        {
            ref var entry = ref keywordTable[keywordHash(str, keywordHashMultiplier)];
            if (entry.text != null && str.SequenceEqual(entry.text))
            {
                return entry.kind;
            }
        }
        return Kind.Unknown;
    }

    /// <summary>C#-only: the shared keyword string equal to <paramref name="str"/>, or null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string lookupKeywordText(ReadOnlySpan<char> str)
    {
        if (str.Length >= minKeywordLength && str.Length <= maxKeywordLength && str[0] >= 'a' && str[0] <= 'z')
        {
            ref var entry = ref keywordTable[keywordHash(str, keywordHashMultiplier)];
            if (entry.text != null && str.SequenceEqual(entry.text))
            {
                return entry.text;
            }
        }
        return null;
    }

    private static readonly (string text, Kind kind)[] s_textToPunctuationEntries =
    [
        ("{", Kind.OpenBraceToken),
        ("}", Kind.CloseBraceToken),
        ("(", Kind.OpenParenToken),
        (")", Kind.CloseParenToken),
        ("[", Kind.OpenBracketToken),
        ("]", Kind.CloseBracketToken),
        (".", Kind.DotToken),
        ("...", Kind.DotDotDotToken),
        (";", Kind.SemicolonToken),
        (",", Kind.CommaToken),
        ("<", Kind.LessThanToken),
        (">", Kind.GreaterThanToken),
        ("<=", Kind.LessThanEqualsToken),
        (">=", Kind.GreaterThanEqualsToken),
        ("==", Kind.EqualsEqualsToken),
        ("!=", Kind.ExclamationEqualsToken),
        ("===", Kind.EqualsEqualsEqualsToken),
        ("!==", Kind.ExclamationEqualsEqualsToken),
        ("=>", Kind.EqualsGreaterThanToken),
        ("+", Kind.PlusToken),
        ("-", Kind.MinusToken),
        ("**", Kind.AsteriskAsteriskToken),
        ("*", Kind.AsteriskToken),
        ("/", Kind.SlashToken),
        ("%", Kind.PercentToken),
        ("++", Kind.PlusPlusToken),
        ("--", Kind.MinusMinusToken),
        ("<<", Kind.LessThanLessThanToken),
        ("</", Kind.LessThanSlashToken),
        (">>", Kind.GreaterThanGreaterThanToken),
        (">>>", Kind.GreaterThanGreaterThanGreaterThanToken),
        ("&", Kind.AmpersandToken),
        ("|", Kind.BarToken),
        ("^", Kind.CaretToken),
        ("!", Kind.ExclamationToken),
        ("~", Kind.TildeToken),
        ("&&", Kind.AmpersandAmpersandToken),
        ("||", Kind.BarBarToken),
        ("?", Kind.QuestionToken),
        ("??", Kind.QuestionQuestionToken),
        ("?.", Kind.QuestionDotToken),
        (":", Kind.ColonToken),
        ("=", Kind.EqualsToken),
        ("+=", Kind.PlusEqualsToken),
        ("-=", Kind.MinusEqualsToken),
        ("*=", Kind.AsteriskEqualsToken),
        ("**=", Kind.AsteriskAsteriskEqualsToken),
        ("/=", Kind.SlashEqualsToken),
        ("%=", Kind.PercentEqualsToken),
        ("<<=", Kind.LessThanLessThanEqualsToken),
        (">>=", Kind.GreaterThanGreaterThanEqualsToken),
        (">>>=", Kind.GreaterThanGreaterThanGreaterThanEqualsToken),
        ("&=", Kind.AmpersandEqualsToken),
        ("|=", Kind.BarEqualsToken),
        ("^=", Kind.CaretEqualsToken),
        ("||=", Kind.BarBarEqualsToken),
        ("&&=", Kind.AmpersandAmpersandEqualsToken),
        ("??=", Kind.QuestionQuestionEqualsToken),
        ("@", Kind.AtToken),
        ("#", Kind.HashToken),
        ("`", Kind.BacktickToken),
    ];

    private static readonly FrozenDictionary<string, Kind> textToToken = buildTextToToken();

    private static readonly FrozenDictionary<string, Kind>.AlternateLookup<ReadOnlySpan<char>> textToTokenBySpan =
        textToToken.GetAlternateLookup<ReadOnlySpan<char>>();

    private static FrozenDictionary<string, Kind> buildTextToToken()
    {
        var m = new Dictionary<string, Kind>(StringComparer.Ordinal);
        foreach (var (text, kind) in s_textToPunctuationEntries)
        {
            m[text] = kind;
        }
        foreach (var (text, kind) in s_textToKeywordEntries)
        {
            m[text] = kind;
        }
        return m.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public static Kind GetIdentifierToken(string str)
    {
        var keyword = lookupKeyword(str);
        if (keyword != Kind.Unknown)
        {
            return keyword;
        }
        return Kind.Identifier;
    }

    public static bool IsValidIdentifier(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }
        for (var i = 0; i < s.Length;)
        {
            var ch = CharUtil.CodePointAt(s, i, out var size);
            if (i == 0 && !IsIdentifierStart(ch) || i != 0 && !IsIdentifierPart(ch))
            {
                return false;
            }
            i += size;
        }
        return true;
    }

    // Section 6.1.4
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool isWordCharacter(int ch) => StringUtil.IsASCIILetter(ch) || StringUtil.IsDigit(ch) || ch == '_';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsIdentifierStart(int ch) =>
        StringUtil.IsASCIILetter(ch) || ch == '_' || ch == '$' || ch >= CharUtil.RuneSelf && StringUtil.IsUnicodeIdentifierStart(ch);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsIdentifierPart(int ch) => IsIdentifierPartEx(ch, LanguageVariant.Standard);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsIdentifierPartEx(int ch, LanguageVariant languageVariant) =>
        isWordCharacter(ch) || ch == '$' ||
        ch >= CharUtil.RuneSelf && StringUtil.IsUnicodeIdentifierPart(ch) ||
        languageVariant == LanguageVariant.JSX && ch == '-'; // ":" is part of JSXNamespacedName, but not JSXIdentifier.

    private static readonly string[] tokenToText = buildTokenToText();

    private static string[] buildTokenToText()
    {
        var result = new string[(int)Kind.Count];
        foreach (var (text, kind) in textToToken)
        {
            result[(int)kind] = text;
        }
        for (var i = 0; i < result.Length; i++)
        {
            result[i] ??= "";
        }
        return result;
    }

    public static string TokenToString(Kind token) => tokenToText[(int)token];

    public static Kind StringToToken(string s)
    {
        if (textToToken.TryGetValue(s, out var kind))
        {
            return kind;
        }
        return Kind.Unknown;
    }

    /// <summary>C#-only span overload of <see cref="StringToToken(string)"/>.</summary>
    public static Kind StringToToken(ReadOnlySpan<char> s)
    {
        if (textToTokenBySpan.TryGetValue(s, out var kind))
        {
            return kind;
        }
        return Kind.Unknown;
    }

    public static string[] GetViableKeywordSuggestions()
    {
        var result = new List<string>(s_textToKeywordEntries.Length);
        foreach (var (text, _) in s_textToKeywordEntries)
        {
            if (text.Length > 2)
            {
                result.Add(text);
            }
        }
        return result.ToArray();
    }

    internal static bool couldStartTrivia(string text, int pos)
    {
        // Keep in sync with skipTrivia
        var ch = text[pos];
        switch (ch)
        {
            // Characters that could start normal trivia
            case '\r':
            case '\n':
            case '\t':
            case '\v':
            case '\f':
            case ' ':
            case '/':
            // Characters that could start conflict marker trivia
            case '<':
            case '|':
            case '=':
            case '>':
                return true;
            case '#':
                // Only if its the beginning can we have #! trivia
                return pos == 0;
            default:
                return ch > maxAsciiCharacter;
        }
    }

    public static int SkipTrivia(string text, int pos)
    {
        // PERF: most often, a token starts here, or after one space.
        if ((uint)pos < (uint)text.Length)
        {
            if (cannotBeTrivia(text[pos]))
            {
                return pos;
            }
            if (text[pos] == ' ' && pos + 1 < text.Length && cannotBeTrivia(text[pos + 1]))
            {
                return pos + 1;
            }
        }
        return SkipTriviaEx(text, pos, null);

        static bool cannotBeTrivia(char ch) =>
            StringUtil.IsASCIILetter(ch) || ch is > ' ' and < (char)maxAsciiCharacter and not ('/' or '<' or '|' or '=' or '>' or '#' or '*');
    }

    public static int SkipTriviaEx(string text, int pos, SkipTriviaOptions options)
    {
        if (AstUtil.PositionIsSynthesized(pos))
        {
            return pos;
        }
        options ??= SkipTriviaOptions.Default;

        var span = text.AsSpan();
        var textLen = span.Length;
        var canConsumeStar = false;
        // Keep in sync with couldStartTrivia
        while (true)
        {
            if (pos >= textLen)
            {
                return pos;
            }
            var ch = CharUtil.CodePointAt(span, pos, out var size);
            switch (ch)
            {
                case '\r':
                    if (pos + 1 < textLen && span[pos + 1] == '\n')
                    {
                        pos++;
                    }
                    goto case '\n';
                case '\n':
                    pos++;
                    if (options.StopAfterLineBreak)
                    {
                        return pos;
                    }
                    canConsumeStar = options.InJSDoc;
                    continue;
                case '\t':
                case '\v':
                case '\f':
                case ' ':
                    pos++;
                    continue;
                case '/':
                    if (options.StopAtComments)
                    {
                        break;
                    }
                    if (pos + 1 < textLen)
                    {
                        if (span[pos + 1] == '/')
                        {
                            // PERF: vectorized searches, where Go looks at each character.
                            pos += 2;
                            var lineLength = span[pos..].IndexOfAny(StringUtil.LineBreaks);
                            pos = lineLength < 0 ? textLen : pos + lineLength;
                            canConsumeStar = false;
                            continue;
                        }
                        if (span[pos + 1] == '*')
                        {
                            pos += 2;
                            var commentLength = span[pos..].IndexOf("*/", StringComparison.Ordinal);
                            pos = commentLength < 0 ? textLen : pos + commentLength + 2;
                            canConsumeStar = false;
                            continue;
                        }
                    }
                    break;
                case '<':
                case '|':
                case '=':
                case '>':
                    if (isConflictMarkerTrivia(text, pos))
                    {
                        pos = scanConflictMarkerTrivia(text, pos, null);
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                case '#':
                    if (pos == 0 && isShebangTrivia(text, pos))
                    {
                        pos = scanShebangTrivia(text, pos);
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                case '*':
                    if (canConsumeStar)
                    {
                        pos++;
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                default:
                    if (ch > maxAsciiCharacter && StringUtil.IsWhiteSpaceLike(ch))
                    {
                        pos += size;
                        continue;
                    }
                    break;
            }
            return pos;
        }
    }

    // All conflict markers consist of the same character repeated seven times.  If it is
    // a <<<<<<< or >>>>>>> marker then it is also followed by a space.
    internal const int mergeConflictMarkerLength = 7; // len("<<<<<<<")
    internal const int maxAsciiCharacter = 127;

    internal static bool isConflictMarkerTrivia(ReadOnlySpan<char> text, int pos)
    {
        if (pos < 0)
        {
            throw new InvalidOperationException("pos < 0");
        }

        // Fast reject: a conflict marker is the same unit repeated seven times. If the
        // second unit differs (the overwhelmingly common case for `<`, `>`, `=`, `|`
        // tokens), it cannot be a marker, so skip the line-start check entirely.
        if (pos + 1 >= text.Length || text[pos + 1] != text[pos])
        {
            return false;
        }

        // Conflict markers must be at the start of a line.
        var atLineStart = pos == 0 || StringUtil.IsLineBreak(text[pos - 1]);
        if (!atLineStart && text[pos - 1] > maxAsciiCharacter)
        {
            var prev = CharUtil.CodePointBefore(text, pos, out _);
            atLineStart = StringUtil.IsLineBreak(prev);
        }
        if (atLineStart)
        {
            var ch = text[pos];

            if ((pos + mergeConflictMarkerLength) < text.Length)
            {
                for (var i = 0; i < mergeConflictMarkerLength; i++)
                {
                    if (text[pos + i] != ch)
                    {
                        return false;
                    }
                }

                return ch == '=' || text[pos + mergeConflictMarkerLength] == ' ';
            }
        }

        return false;
    }

    internal static int scanConflictMarkerTrivia(ReadOnlySpan<char> text, int pos, ErrorCallback reportError)
    {
        reportError?.Invoke(Diagnostics.Merge_conflict_marker_encountered, pos, mergeConflictMarkerLength);
        var ch = CharUtil.CodePointAt(text, pos, out var size);
        var length = text.Length;

        if (ch == '<' || ch == '>')
        {
            while (pos < length && !StringUtil.IsLineBreak(ch))
            {
                pos += size;
                ch = CharUtil.CodePointAt(text, pos, out size);
            }
        }
        else
        {
            if (ch != '|' && ch != '=')
            {
                throw new InvalidOperationException("Assertion failed: ch must be either '|' or '='");
            }
            // Consume everything from the start of a ||||||| or ======= marker to the start
            // of the next ======= or >>>>>>> marker.
            while (pos < length)
            {
                var currentChar = text[pos];
                if ((currentChar == '=' || currentChar == '>') && currentChar != ch && isConflictMarkerTrivia(text, pos))
                {
                    break;
                }

                pos++;
            }
        }

        return pos;
    }

    internal static bool isShebangTrivia(string text, int pos)
    {
        if (text.Length < 2)
        {
            return false;
        }
        if (pos != 0)
        {
            throw new InvalidOperationException("Shebangs check must only be done at the start of the file");
        }
        return text[0] == '#' && text[1] == '!';
    }

    internal static int scanShebangTrivia(string text, int pos)
    {
        pos += 2;
        while (pos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (StringUtil.IsLineBreak(ch))
            {
                break;
            }
            pos += size;
        }
        return pos;
    }

    public static string GetShebang(string text)
    {
        if (!isShebangTrivia(text, 0))
        {
            return "";
        }

        var end = scanShebangTrivia(text, 0);
        return text[..end];
    }

    /// <summary>
    /// GetStringLiteralSourceOffset returns the offset in contents, the source text
    /// between the delimiters of a string or no-substitution template literal, at
    /// which the first valueOffset units of the literal's value end. It returns -1
    /// if that point is inside an escape sequence or past the end of the value.
    /// </summary>
    public static int GetStringLiteralSourceOffset(string contents, int valueOffset, bool isTemplate)
    {
        // UTF16: Go measures valueOffset and len(value) in UTF-8 bytes of the value; both are UTF-16 units here.
        var s = Scanner.NewScanner();
        s.SetText(contents);
        var value = 0;
        while (value < valueOffset && s.st.pos < contents.Length)
        {
            if (contents[s.st.pos] == '\\')
            {
                value += s.scanEscapeSequence(EscapeSequenceScanningFlags.String | EscapeSequenceScanningFlags.ReportErrors).Length;
            }
            else if (isTemplate && contents[s.st.pos] == '\r')
            {
                // Template values normalize CR and CRLF to LF.
                s.st.pos++;
                if (s.@char() == '\n')
                {
                    s.st.pos++;
                }
                value++;
            }
            else
            {
                s.st.pos++;
                value++;
            }
        }
        if (value != valueOffset)
        {
            return -1;
        }
        return s.st.pos;
    }

    public static Scanner GetScannerForSourceFile(SourceFile sourceFile, int pos) => startScanner(Scanner.NewScanner(), sourceFile, pos);

    // C#-only: the scanner of the two functions that look at a single token. They are not called while it is in use.
    [ThreadStatic]
    private static Scanner t_tokenScanner;

    private static Scanner startScanner(Scanner s, SourceFile sourceFile, int pos)
    {
        s.text = sourceFile.Text();
        s.st.pos = pos;
        s.textEnd = s.text.Length;
        s.end = s.text.Length;
        s.languageVariant = sourceFile.LanguageVariant;
        s.Scan();
        return s;
    }

    public static Kind ScanTokenAtPosition(SourceFile sourceFile, int pos)
    {
        var s = startScanner(t_tokenScanner ??= Scanner.NewScanner(), sourceFile, pos);
        var token = s.st.token;
        s.Reset(); // the text of the file must not stay here
        return token;
    }

    public static TextRange GetRangeOfTokenAtPosition(SourceFile sourceFile, int pos)
    {
        var s = startScanner(t_tokenScanner ??= Scanner.NewScanner(), sourceFile, pos);
        var range = CoreUtil.NewTextRange(s.st.tokenStart, s.st.pos);
        s.Reset(); // the text of the file must not stay here
        return range;
    }

    public static int GetTokenPosOfNode(Node node, SourceFile sourceFile, bool includeJSDoc)
    {
        // With nodes that have no width (i.e. 'Missing' nodes), we actually *don't*
        // want to skip trivia because this will launch us forward to the next token.
        if (AstUtil.NodeIsMissing(node))
        {
            return node.Pos();
        }
        if (AstUtil.IsJSDocNode(node) || node.Kind == Kind.JsxText)
        {
            // JsxText cannot actually contain comments, even though the scanner will think it sees comments
            return SkipTriviaEx(sourceFile.Text(), node.Pos(), new SkipTriviaOptions { StopAtComments = true });
        }
        if (includeJSDoc && node.JSDoc(sourceFile) is { Length: > 0 } jsdoc)
        {
            return GetTokenPosOfNode(jsdoc[0], sourceFile, false /*includeJSDoc*/);
        }
        return SkipTriviaEx(sourceFile.Text(), node.Pos(), new SkipTriviaOptions { InJSDoc = (node.Flags & NodeFlags.JSDoc) != 0 });
    }

    internal static TextRange getErrorRangeForArrowFunction(SourceFile sourceFile, Node node)
    {
        var pos = SkipTrivia(sourceFile.Text(), node.Pos());
        var body = node.Body();
        if (body != null && body.Kind == Kind.Block)
        {
            var startLine = GetECMALineOfPosition(sourceFile, body.Pos());
            var endLine = GetECMALineOfPosition(sourceFile, body.End());
            if (startLine < endLine)
            {
                // The arrow function spans multiple lines, make the error span be the first line, inclusive.
                return CoreUtil.NewTextRange(pos, GetECMAEndLinePosition(sourceFile, startLine) + 1);
            }
        }
        return CoreUtil.NewTextRange(pos, node.End());
    }

    internal static Node findOriginatingJSDocSatisfiesTag(SourceFile sourceFile, Node node)
    {
        var targetType = node.AsSatisfiesExpression().Type;
        if ((targetType.Flags & NodeFlags.Reparsed) == 0)
        {
            return null;
        }
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            if ((current.Flags & NodeFlags.HasJSDoc) == 0)
            {
                continue;
            }
            Node firstSatisfiesTag = null;
            var jsDocs = current.EagerJSDoc(sourceFile);
            if (jsDocs != null)
            {
                foreach (var jsDoc in jsDocs)
                {
                    var tags = jsDoc.AsJSDoc().Tags;
                    if (tags != null)
                    {
                        foreach (var tag in tags.Nodes)
                        {
                            if (!AstUtil.IsJSDocSatisfiesTag(tag))
                            {
                                continue;
                            }
                            firstSatisfiesTag ??= tag;
                            var typeExpr = tag.AsJSDocSatisfiesTag().TypeExpression;
                            if (typeExpr != null)
                            {
                                var t = typeExpr.Type();
                                if (t != null && t.Loc == targetType.Loc)
                                {
                                    return tag;
                                }
                            }
                        }
                    }
                }
            }
            return firstSatisfiesTag;
        }
        return null;
    }

    public static TextRange GetErrorRangeForNode(SourceFile sourceFile, Node node)
    {
        var errorNode = node;
        switch (node.Kind)
        {
            case Kind.SourceFile:
            {
                var pos = SkipTrivia(sourceFile.Text(), 0);
                if (pos == sourceFile.Text().Length)
                {
                    return CoreUtil.NewTextRange(0, 0);
                }
                return GetRangeOfTokenAtPosition(sourceFile, pos);
            }
            // This list is a work in progress. Add missing node kinds to improve their error spans
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
                if ((node.Flags & NodeFlags.Reparsed) != 0)
                {
                    errorNode = node;
                    break;
                }
                goto case Kind.VariableDeclaration;
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.EnumDeclaration:
            case Kind.EnumMember:
            case Kind.FunctionExpression:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.NamespaceImport:
                errorNode = AstUtil.GetNameOfDeclaration(node);
                break;
            case Kind.ClassExpression:
                errorNode = node.Name();
                break;
            case Kind.ArrowFunction:
                return getErrorRangeForArrowFunction(sourceFile, node);
            case Kind.CaseClause:
            case Kind.DefaultClause:
            {
                var start = SkipTrivia(sourceFile.Text(), node.Pos());
                var end = node.End();
                var statements = node.Statements();
                if (statements != null && statements.Length != 0)
                {
                    end = statements[0].Pos();
                }
                return CoreUtil.NewTextRange(start, end);
            }
            case Kind.ReturnStatement:
            case Kind.YieldExpression:
            {
                var pos = SkipTrivia(sourceFile.Text(), node.Pos());
                return GetRangeOfTokenAtPosition(sourceFile, pos);
            }
            case Kind.SatisfiesExpression:
            {
                var jsDocSatisfiesTag = findOriginatingJSDocSatisfiesTag(sourceFile, node);
                if (jsDocSatisfiesTag != null)
                {
                    var p = SkipTrivia(sourceFile.Text(), jsDocSatisfiesTag.TagName().Pos());
                    return GetRangeOfTokenAtPosition(sourceFile, p);
                }
                var pos = SkipTrivia(sourceFile.Text(), node.AsSatisfiesExpression().Expression.End());
                return GetRangeOfTokenAtPosition(sourceFile, pos);
            }
            case Kind.Constructor:
            {
                if ((node.Flags & NodeFlags.Reparsed) != 0)
                {
                    errorNode = node;
                    break;
                }
                var scanner = GetScannerForSourceFile(sourceFile, node.Pos());
                var start = scanner.TokenStart();
                while (scanner.Token() != Kind.ConstructorKeyword && scanner.Token() != Kind.StringLiteral && scanner.Token() != Kind.EndOfFile)
                {
                    scanner.Scan();
                }
                return CoreUtil.NewTextRange(start, scanner.TokenEnd());
            }
        }
        if (errorNode == null)
        {
            // If we don't have a better node, then just set the error on the first token of
            // construct.
            return GetRangeOfTokenAtPosition(sourceFile, node.Pos());
        }
        var errorPos = errorNode.Pos();
        if (!AstUtil.NodeIsMissing(errorNode) && !AstUtil.IsJsxText(errorNode))
        {
            errorPos = SkipTrivia(sourceFile.Text(), errorPos);
        }
        return CoreUtil.NewTextRange(errorPos, errorNode.End());
    }

    public static int ComputeLineOfPosition(ReadOnlySpan<int> lineStarts, int pos)
    {
        var low = 0;
        var high = lineStarts.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var value = lineStarts[middle];
            if (value < pos)
            {
                low = middle + 1;
            }
            else if (value > pos)
            {
                high = middle - 1;
            }
            else
            {
                return middle;
            }
        }
        return low - 1;
    }

    public static int[] GetECMALineStarts(SourceFileLike sourceFile) => sourceFile.ECMALineMap();

    public static int GetECMALineOfPosition(SourceFileLike sourceFile, int pos)
    {
        var lineMap = GetECMALineStarts(sourceFile);
        return ComputeLineOfPosition(lineMap, pos);
    }

    /// <summary>
    /// GetECMALineAndUTF16CharacterOfPosition returns the 0-based line number and the
    /// UTF-16 code unit offset from the start of that line for the given position.
    /// Uses ECMAScript line separators (LF, CR, CRLF, LS, PS).
    /// </summary>
    public static (int line, int character) GetECMALineAndUTF16CharacterOfPosition(SourceFileLike sourceFile, int pos)
    {
        var lineMap = GetECMALineStarts(sourceFile);
        var line = ComputeLineOfPosition(lineMap, pos);
        // UTF16: Go converts the byte span to a UTF-16 length; positions are already UTF-16 here.
        var character = pos - lineMap[line];
        return (line, character);
    }

    /// <summary>
    /// GetECMALineAndByteOffsetOfPosition returns the 0-based line number and the raw offset from the start of that
    /// line. DIVERGENCE (UTF-16): Go returns a UTF-8 byte offset; positions here are UTF-16, so this returns the
    /// UTF-16 offset (identical to <see cref="GetECMALineAndUTF16CharacterOfPosition"/>).
    /// </summary>
    public static (int line, int byteOffset) GetECMALineAndByteOffsetOfPosition(SourceFileLike sourceFile, int pos)
    {
        var lineMap = GetECMALineStarts(sourceFile);
        var line = ComputeLineOfPosition(lineMap, pos);
        var byteOffset = pos - lineMap[line];
        return (line, byteOffset);
    }

    public static int GetECMAEndLinePosition(SourceFile sourceFile, int line)
    {
        var pos = GetECMALineStarts(sourceFile)[line];
        var text = sourceFile.Text();
        while (true)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (size == 0 || StringUtil.IsLineBreak(ch))
            {
                return pos - 1;
            }
            pos += size;
        }
    }

    /// <summary>
    /// GetECMAPositionOfLineAndUTF16Character converts a 0-based line number and UTF-16
    /// code unit character offset back to an absolute position in the source text.
    /// Uses ECMAScript line separators.
    /// </summary>
    public static int GetECMAPositionOfLineAndUTF16Character(SourceFileLike sourceFile, int line, int character)
    {
        var lineStarts = GetECMALineStarts(sourceFile);
        return ComputePositionOfLineAndUTF16Character(lineStarts, line, character, sourceFile.Text(), false);
    }

    /// <summary>
    /// GetECMAPositionOfLineAndByteOffset converts a 0-based line number and offset
    /// from line start back to an absolute position in the source text.
    /// </summary>
    public static int GetECMAPositionOfLineAndByteOffset(SourceFileLike sourceFile, int line, int byteOffset) =>
        ComputePositionOfLineAndByteOffset(GetECMALineStarts(sourceFile), line, byteOffset);

    /// <summary>ComputePositionOfLineAndByteOffset computes a position from a line and raw offset from the line start.</summary>
    public static int ComputePositionOfLineAndByteOffset(ReadOnlySpan<int> lineStarts, int line, int byteOffset)
    {
        if (line < 0 || line >= lineStarts.Length)
        {
            throw new InvalidOperationException($"Bad line number. Line: {line}, lineStarts.length: {lineStarts.Length}.");
        }
        return lineStarts[line] + byteOffset;
    }

    /// <summary>
    /// ComputePositionOfLineAndUTF16Character converts a line and UTF-16 character offset
    /// back to a position. The character parameter is measured in UTF-16 code units.
    /// It scans from the line start to correctly handle supplementary characters.
    /// When allowEdits is true, out-of-range values are clamped instead of throwing.
    /// </summary>
    public static int ComputePositionOfLineAndUTF16Character(ReadOnlySpan<int> lineStarts, int line, int character, string text, bool allowEdits)
    {
        if (line < 0 || line >= lineStarts.Length)
        {
            if (allowEdits)
            {
                // Clamp line to nearest allowable value
                if (line < 0)
                {
                    line = 0;
                }
                else if (line >= lineStarts.Length)
                {
                    line = lineStarts.Length - 1;
                }
            }
            else
            {
                throw new InvalidOperationException($"Bad line number. Line: {line}, lineStarts.length: {lineStarts.Length}.");
            }
        }

        var lineStart = lineStarts[line];

        if (character > 0)
        {
            // UTF-16 character offset: scan from line start counting UTF-16 code units.
            var lineEnd = text.Length;
            if (line + 1 < lineStarts.Length)
            {
                lineEnd = lineStarts[line + 1];
            }
            var utf16Count = 0;
            var pos = lineStart;
            while (pos < lineEnd)
            {
                if (utf16Count >= character)
                {
                    break;
                }
                CharUtil.CodePointAt(text, pos, out var size);
                utf16Count += size;
                pos += size;
            }
            if (!allowEdits)
            {
                if (pos == lineEnd && utf16Count < character)
                {
                    throw new InvalidOperationException($"Bad UTF-16 character offset. Line: {line}, character: {character}.");
                }
                Debug.Assert(pos <= text.Length);
                return pos;
            }
            if (pos > text.Length)
            {
                return text.Length;
            }
            return pos;
        }

        // Character is 0: line start position.
        var res = lineStart;

        if (allowEdits)
        {
            if (res > text.Length)
            {
                return text.Length;
            }
            return res;
        }
        Debug.Assert(res <= text.Length); // Allow single character overflow for trailing newline
        return res;
    }

    public static CommentRangeEnumerable GetLeadingCommentRanges(NodeFactory f, string text, int pos) => new(f, text, pos, false);

    public static CommentRangeEnumerable GetTrailingCommentRanges(NodeFactory f, string text, int pos) => new(f, text, pos, true);

    /// <summary>
    /// C#-only: true if there is no comment at the position, by a look at the first character that is not a space. The printer asks
    /// for the comments of every node, and nearly none has any. False if the ranges have to be enumerated to know.
    /// </summary>
    internal static bool hasNoCommentAt(string text, int pos, bool trailing)
    {
        for (var i = pos; (uint)i < (uint)text.Length; i++)
        {
            switch (text[i])
            {
                case ' ' or '\t':
                    continue;
                case '\n' or '\r':
                    if (trailing)
                    {
                        return true;
                    }
                    continue;
                case '/' or '#' or '\v' or '\f' or >= (char)CharUtil.RuneSelf:
                    return false;
                default:
                    return true;
            }
        }
        return false;
    }
}

public sealed class SkipTriviaOptions
{
    internal static readonly SkipTriviaOptions Default = new();

    public bool StopAfterLineBreak;
    public bool StopAtComments;
    public bool InJSDoc;
}

/// <summary>
/// Go: <c>iterateCommentRanges</c> returns an <c>iter.Seq[ast.CommentRange]</c>. C#: an allocation-free enumerable
/// struct whose enumerator runs the same state machine. Single-line comment ranges include the leading double-slash
/// characters but not the ending line break. Multi-line comment ranges include the leading slash-asterisk and
/// trailing asterisk-slash characters.
/// </summary>
public readonly struct CommentRangeEnumerable(NodeFactory f, string text, int pos, bool trailing)
{
    public CommentRangeEnumerator GetEnumerator() => new(f, text, pos, trailing);

    /// <summary>Collects all ranges (convenience; allocates).</summary>
    public List<CommentRange> ToList()
    {
        var list = new List<CommentRange>();
        foreach (var c in this)
        {
            list.Add(c);
        }
        return list;
    }
}

public struct CommentRangeEnumerator
{
    private readonly NodeFactory f;
    private readonly string text;
    private readonly bool trailing;
    private int pos;
    private int pendingPos;
    private int pendingEnd;
    private Kind pendingKind;
    private bool pendingHasTrailingNewLine;
    private bool hasPendingCommentRange;
    private bool collecting;
    private bool done;
    private CommentRange current;

    internal CommentRangeEnumerator(NodeFactory f, string text, int pos, bool trailing)
    {
        this.f = f;
        this.text = text;
        this.trailing = trailing;
        collecting = trailing;
        if (pos == 0)
        {
            collecting = true;
            if (ScannerUtil.isShebangTrivia(text, pos))
            {
                pos = ScannerUtil.scanShebangTrivia(text, pos);
            }
        }
        this.pos = pos;
    }

    public readonly CommentRange Current => current;

    private CommentRange newRange() =>
        f != null
            ? f.NewCommentRange(pendingKind, pendingPos, pendingEnd, pendingHasTrailingNewLine)
            : new CommentRange { TextRange = CoreUtil.NewTextRange(pendingPos, pendingEnd), Kind = pendingKind, HasTrailingNewLine = pendingHasTrailingNewLine };

    public bool MoveNext()
    {
        if (done)
        {
            return false;
        }
        var text = this.text;
        while (pos >= 0 && pos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            switch (ch)
            {
                case '\r':
                    if (pos + 1 < text.Length && text[pos + 1] == '\n')
                    {
                        pos++;
                    }
                    goto case '\n';
                case '\n':
                    pos++;
                    if (trailing)
                    {
                        goto scanDone;
                    }

                    collecting = true;
                    if (hasPendingCommentRange)
                    {
                        pendingHasTrailingNewLine = true;
                    }

                    continue;
                case '\t':
                case '\v':
                case '\f':
                case ' ':
                    pos++;
                    continue;
                case '/':
                {
                    var nextChar = '\0';
                    if (pos + 1 < text.Length)
                    {
                        nextChar = text[pos + 1];
                    }
                    var hasTrailingNewLine = false;
                    if (nextChar == '/' || nextChar == '*')
                    {
                        var kind = nextChar == '/' ? Kind.SingleLineCommentTrivia : Kind.MultiLineCommentTrivia;

                        var startPos = pos;
                        pos += 2;
                        if (nextChar == '/')
                        {
                            var length = text.AsSpan(pos).IndexOfAny(StringUtil.LineBreaks);
                            hasTrailingNewLine = length >= 0;
                            pos = length < 0 ? text.Length : pos + length;
                        }
                        else
                        {
                            var i = text.AsSpan(pos).IndexOf("*/", StringComparison.Ordinal);
                            if (i >= 0)
                            {
                                pos += i + 2;
                            }
                            else
                            {
                                pos = text.Length;
                            }
                        }

                        if (collecting)
                        {
                            var yield = false;
                            if (hasPendingCommentRange)
                            {
                                current = newRange();
                                yield = true;
                            }

                            pendingPos = startPos;
                            pendingEnd = pos;
                            pendingKind = kind;
                            pendingHasTrailingNewLine = hasTrailingNewLine;
                            hasPendingCommentRange = true;
                            if (yield)
                            {
                                return true;
                            }
                        }

                        continue;
                    }
                    goto scanDone;
                }
                default:
                    if (ch > ScannerUtil.maxAsciiCharacter && StringUtil.IsWhiteSpaceLike(ch))
                    {
                        if (hasPendingCommentRange && StringUtil.IsLineBreak(ch))
                        {
                            pendingHasTrailingNewLine = true;
                        }
                        pos += size;
                        continue;
                    }
                    goto scanDone;
            }
        }

    scanDone:
        done = true;
        if (hasPendingCommentRange)
        {
            current = newRange();
            return true;
        }
        return false;
    }
}
