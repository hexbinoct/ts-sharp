// Ported from TypeScript v7.1.2: tsc/internal/format/scanner.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public readonly record struct TextRangeWithKind(TextRange Loc, Kind Kind)
{
    public static TextRangeWithKind NewTextRangeWithKind(int pos, int end, Kind kind) => new(new TextRange(pos, end), kind);
}

/// <summary>
/// The token stream of the formatter: tokens with their leading and trailing trivia, rescanned when the node they belong
/// to says that the plain scanner stops too early (<c>&gt;=</c>, regular expressions, template parts, JSX).
/// </summary>
/// <remarks>
/// Go hands out a <c>tokenInfo</c> with copies of both trivia lists. The current token's lists only change in
/// <see cref="advance"/>, <see cref="skipToStartOf"/> and <see cref="skipToEndOf"/>, which also drop the current token,
/// so here <see cref="readTokenInfo"/> returns the token alone and the lists are read from the two reused buffers behind
/// <see cref="LeadingTrivia"/> and <see cref="TrailingTrivia"/>.
/// </remarks>
internal sealed class FormattingScanner
{
    private enum ScanAction : byte
    {
        Scan,
        RescanGreaterThanToken,
        RescanSlashToken,
        RescanTemplateToken,
        RescanJsxIdentifier,
        RescanJsxText,
        RescanJsxAttributeValue,
        RescanLessThanSlashToken,
    }

    private readonly Scanner s = Scanner.NewScanner();
    private readonly StringInterner interner = new(256);
    private readonly List<TextRangeWithKind> leadingTrivia = [];
    private readonly List<TextRangeWithKind> trailingTrivia = [];
    private int startPos;
    private int endPos;
    private int savedPos;
    private bool hasLastTokenInfo;
    private TextRangeWithKind lastToken;
    private ScanAction lastScanAction;
    private bool wasNewLine;

    // PERF: Go allocates a scanner per request. One per thread is kept with its buffers and interned identifiers (the
    // scanner makes a string for every distinct token value), so formatting on every keystroke does not allocate them again.
    [ThreadStatic]
    private static FormattingScanner t_cached;

    private const int MaxCachedStrings = 16 * 1024;

    /// <summary>Go: <c>newFormattingScanner</c>, which also runs the worker.</summary>
    internal static List<TextChange> Run(string text, LanguageVariant languageVariant, int startPos, int endPos, FormatSpanWorker worker)
    {
        var scanner = t_cached ?? new FormattingScanner();
        t_cached = null;

        scanner.s.SetInterner(scanner.interner);
        scanner.s.SetSkipTrivia(false);
        scanner.s.SetLanguageVariant(languageVariant);
        scanner.s.SetText(text);
        scanner.s.ResetTokenState(startPos);
        scanner.startPos = startPos;
        scanner.endPos = endPos;
        scanner.savedPos = 0;
        scanner.hasLastTokenInfo = false;
        scanner.lastToken = default;
        scanner.lastScanAction = ScanAction.Scan;
        scanner.wasNewLine = true;
        scanner.leadingTrivia.Clear();
        scanner.trailingTrivia.Clear();

        var res = worker.execute(scanner);

        // Not returned to the cache after an exception.
        scanner.s.Reset();
        if (scanner.interner.Count > MaxCachedStrings)
        {
            scanner.interner.Clear();
        }
        t_cached = scanner;

        return res;
    }

    /// <summary>The trivia before the current token (Go: <c>getCurrentLeadingTrivia</c> and <c>tokenInfo.leadingTrivia</c>).</summary>
    internal ReadOnlySpan<TextRangeWithKind> LeadingTrivia => CollectionsMarshal.AsSpan(leadingTrivia);

    /// <summary>The trivia between the token read last and the end of its line (Go: <c>tokenInfo.trailingTrivia</c>).</summary>
    internal ReadOnlySpan<TextRangeWithKind> TrailingTrivia => CollectionsMarshal.AsSpan(trailingTrivia);

    internal void advance()
    {
        hasLastTokenInfo = false;
        var isStarted = s.TokenFullStart() != startPos;

        if (isStarted)
        {
            wasNewLine = trailingTrivia.Count > 0 && trailingTrivia[^1].Kind == Kind.NewLineTrivia;
        }
        else
        {
            s.Scan();
        }

        leadingTrivia.Clear();
        trailingTrivia.Clear();

        var pos = s.TokenFullStart();

        // Read leading trivia and token
        while (pos < endPos)
        {
            var t = s.Token();
            if (!AstUtil.IsTrivia(t))
            {
                break;
            }

            // consume leading trivia
            s.Scan();
            var end = s.TokenFullStart();
            leadingTrivia.Add(new TextRangeWithKind(new TextRange(pos, end), t));

            pos = end;
        }

        savedPos = s.TokenFullStart();
    }

    private static bool shouldRescanGreaterThanToken(Node node)
    {
        switch (node.Kind)
        {
            case Kind.GreaterThanEqualsToken:
            case Kind.GreaterThanGreaterThanEqualsToken:
            case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
            case Kind.GreaterThanGreaterThanGreaterThanToken:
            case Kind.GreaterThanGreaterThanToken:
                return true;
        }
        return false;
    }

    private static bool shouldRescanJsxIdentifier(Node node)
    {
        if (node.Parent != null)
        {
            switch (node.Parent.Kind)
            {
                case Kind.JsxAttribute:
                case Kind.JsxOpeningElement:
                case Kind.JsxClosingElement:
                case Kind.JsxSelfClosingElement:
                case Kind.JsxNamespacedName:
                    // May parse an identifier like `module-layout`; that will be scanned as a keyword at first, but we should parse the whole thing to get an identifier.
                    return AstUtil.IsKeywordKind(node.Kind) || node.Kind == Kind.Identifier;
                case Kind.PropertyAccessExpression:
                    // The leftmost name of a dotted JSX tag name (e.g. `a-b` in `<a-b.c>`) may contain hyphens, so rescan it as a JSX identifier.
                    return (AstUtil.IsKeywordKind(node.Kind) || node.Kind == Kind.Identifier) && isLeftmostJsxTagName(node);
            }
        }
        return false;
    }

    private static bool isLeftmostJsxTagName(Node node)
    {
        // Go: ast.FindAncestorOrQuit with a function literal.
        for (var n = node; n != null && n.Parent != null; n = n.Parent)
        {
            if (AstUtil.IsJsxTagName(n))
            {
                return true;
            }
            if (!(AstUtil.IsPropertyAccessExpression(n.Parent) && n.Parent.Expression() == n))
            {
                return false;
            }
        }
        return false;
    }

    private bool shouldRescanJsxText(Node node)
    {
        if (AstUtil.IsJsxText(node))
        {
            return true;
        }
        if (!AstUtil.IsJsxElement(node) || !hasLastTokenInfo)
        {
            return false;
        }

        return lastToken.Kind == Kind.JsxText;
    }

    private static bool shouldRescanLessThanSlashToken(Node container) =>
        container.Kind is Kind.JsxClosingElement or Kind.JsxClosingFragment;

    private static bool shouldRescanSlashToken(Node container) => container.Kind == Kind.RegularExpressionLiteral;

    private static bool shouldRescanTemplateToken(Node container) => container.Kind is Kind.TemplateMiddle or Kind.TemplateTail;

    private static bool shouldRescanJsxAttributeValue(Node node) =>
        node.Parent != null && AstUtil.IsJsxAttribute(node.Parent) && node.Parent.Initializer() == node;

    private static bool startsWithSlashToken(Kind t) => t is Kind.SlashToken or Kind.SlashEqualsToken;

    private static TextRangeWithKind fixTokenKind(TextRangeWithKind token, Node container)
    {
        if (AstUtil.IsTokenKind(container.Kind) && token.Kind != container.Kind)
        {
            return new TextRangeWithKind(token.Loc, container.Kind);
        }
        return token;
    }

    /// <summary>Reads the current token as a token of <paramref name="n"/>, along with its trailing trivia.</summary>
    internal TextRangeWithKind readTokenInfo(Node n)
    {
        Debug.Assert(isOnToken());

        // normally scanner returns the smallest available token
        // check the kind of context node to determine if scanner should have more greedy behavior and consume more text.

        ScanAction expectedScanAction;
        if (shouldRescanGreaterThanToken(n))
        {
            expectedScanAction = ScanAction.RescanGreaterThanToken;
        }
        else if (shouldRescanSlashToken(n))
        {
            expectedScanAction = ScanAction.RescanSlashToken;
        }
        else if (shouldRescanTemplateToken(n))
        {
            expectedScanAction = ScanAction.RescanTemplateToken;
        }
        else if (shouldRescanJsxIdentifier(n))
        {
            expectedScanAction = ScanAction.RescanJsxIdentifier;
        }
        else if (shouldRescanJsxText(n))
        {
            expectedScanAction = ScanAction.RescanJsxText;
        }
        else if (shouldRescanJsxAttributeValue(n))
        {
            expectedScanAction = ScanAction.RescanJsxAttributeValue;
        }
        else if (shouldRescanLessThanSlashToken(n))
        {
            expectedScanAction = ScanAction.RescanLessThanSlashToken;
        }
        else
        {
            expectedScanAction = ScanAction.Scan;
        }

        if (hasLastTokenInfo && expectedScanAction == lastScanAction)
        {
            // readTokenInfo was called before with the same expected scan action.
            // No need to re-scan text, return existing 'lastToken'
            // it is ok to call fixTokenKind here since it does not affect
            // what portion of text is consumed. In contrast rescanning can change it,
            // i.e. for '>=' when originally scanner eats just one character
            // and rescanning forces it to consume more.
            lastToken = fixTokenKind(lastToken, n);
            return lastToken;
        }

        if (s.TokenFullStart() != savedPos)
        {
            // readTokenInfo was called before but scan action differs - rescan text
            s.ResetTokenState(savedPos);
            s.Scan();
        }

        var currentToken = getNextToken(n, expectedScanAction);

        var token = TextRangeWithKind.NewTextRangeWithKind(s.TokenFullStart(), s.TokenEnd(), currentToken);

        // consume trailing trivia
        trailingTrivia.Clear();
        while (s.TokenFullStart() < endPos)
        {
            currentToken = s.Scan();
            if (!AstUtil.IsTrivia(currentToken))
            {
                break;
            }

            trailingTrivia.Add(TextRangeWithKind.NewTextRangeWithKind(s.TokenFullStart(), s.TokenEnd(), currentToken));

            if (currentToken == Kind.NewLineTrivia)
            {
                // move past new line
                s.Scan();
                break;
            }
        }

        hasLastTokenInfo = true;
        lastToken = fixTokenKind(token, n);

        return lastToken;
    }

    private Kind getNextToken(Node n, ScanAction expectedScanAction)
    {
        var token = s.Token();
        lastScanAction = ScanAction.Scan;
        switch (expectedScanAction)
        {
            case ScanAction.RescanGreaterThanToken:
                if (token == Kind.GreaterThanToken)
                {
                    lastScanAction = ScanAction.RescanGreaterThanToken;
                    var newToken = s.ReScanGreaterThanToken();
                    Debug.Assert(n.Kind == newToken);
                    return newToken;
                }
                break;
            case ScanAction.RescanSlashToken:
                if (startsWithSlashToken(token))
                {
                    lastScanAction = ScanAction.RescanSlashToken;
                    var newToken = s.ReScanSlashToken();
                    Debug.Assert(n.Kind == newToken);
                    return newToken;
                }
                break;
            case ScanAction.RescanTemplateToken:
                if (token == Kind.CloseBraceToken)
                {
                    lastScanAction = ScanAction.RescanTemplateToken;
                    return s.ReScanTemplateToken(false /*isTaggedTemplate*/);
                }
                break;
            case ScanAction.RescanJsxIdentifier:
                lastScanAction = ScanAction.RescanJsxIdentifier;
                return s.ScanJsxIdentifier();
            case ScanAction.RescanJsxText:
                lastScanAction = ScanAction.RescanJsxText;
                return s.ReScanJsxToken(false /*allowMultilineJsxText*/);
            case ScanAction.RescanJsxAttributeValue:
                lastScanAction = ScanAction.RescanJsxAttributeValue;
                return s.ReScanJsxAttributeValue();
            case ScanAction.RescanLessThanSlashToken:
                if (token == Kind.LessThanToken)
                {
                    // The parser scans `</` of a closing tag as one token, so a `/*` right after `<` isn't a comment
                    lastScanAction = ScanAction.RescanLessThanSlashToken;
                    return s.ReScanJsxToken(false /*allowMultilineJsxText*/);
                }
                break;
            case ScanAction.Scan:
                // no rescan needed; the token was already produced by the normal scan
                break;
            default:
                Debug.AssertNever(expectedScanAction, "unhandled scan action kind");
                break;
        }
        return token;
    }

    internal TextRangeWithKind readEOFTokenRange()
    {
        Debug.Assert(isOnEOF());
        return TextRangeWithKind.NewTextRangeWithKind(s.TokenFullStart(), s.TokenEnd(), Kind.EndOfFile);
    }

    internal bool isOnToken()
    {
        var current = hasLastTokenInfo ? lastToken.Kind : s.Token();
        return current != Kind.EndOfFile && !AstUtil.IsTrivia(current);
    }

    internal bool isOnEOF()
    {
        var current = hasLastTokenInfo ? lastToken.Kind : s.Token();
        return current == Kind.EndOfFile;
    }

    internal void skipToEndOf(TextRange r) => skipTo(r.End);

    internal void skipToStartOf(TextRange r) => skipTo(r.Pos);

    private void skipTo(int pos)
    {
        s.ResetTokenState(pos);
        savedPos = s.TokenFullStart();
        lastScanAction = ScanAction.Scan;
        hasLastTokenInfo = false;
        wasNewLine = false;
        leadingTrivia.Clear();
        trailingTrivia.Clear();
    }

    internal bool lastTrailingTriviaWasNewLine() => wasNewLine;

    internal int getTokenFullStart() => hasLastTokenInfo ? lastToken.Loc.Pos : s.TokenFullStart();
}
