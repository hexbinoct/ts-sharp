// Ported from TypeScript v7.1.2: tsc/internal/format/context.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Runtime.Intrinsics;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public sealed partial class FormattingContext
{
    internal TextRangeWithKind currentTokenSpan;
    internal TextRangeWithKind nextTokenSpan;
    internal Node contextNode;
    internal Node currentTokenParent;
    internal Node nextTokenParent;

    private Tristate contextNodeAllOnSameLine;
    private Tristate nextNodeAllOnSameLine;
    private bool tokensAreOnSameLine;
    private Tristate contextNodeBlockIsOnOneLine;
    private Tristate nextNodeBlockIsOnOneLine;

    // C#-only: the rules whose settings predicates hold (see RulesMap).
    internal readonly Vector256<ulong> rulesForOptions;

    public readonly SourceFile SourceFile;
    public readonly FormatRequestKind FormattingRequestKind;
    public readonly FormatCodeSettings Options;

    private FormattingContext(SourceFile file, FormatRequestKind kind, FormatCodeSettings options)
    {
        SourceFile = file;
        FormattingRequestKind = kind;
        Options = options;
        rulesForOptions = RulesMap.RulesForOptions(FormatUtil.getOptionFacts(options));
    }

    public static FormattingContext NewFormattingContext(SourceFile file, FormatRequestKind kind, FormatCodeSettings options) =>
        new(file, kind, options);

    /// <summary>
    /// Go computes the lines of both tokens again for <see cref="TokensAreOnSameLine"/>; the caller has just looked them
    /// up, so it passes them.
    /// </summary>
    internal void UpdateContext(in TextRangeWithKind cur, int curStartLine, Node curParent, in TextRangeWithKind next, int nextStartLine, Node nextParent, Node commonParent)
    {
        if (curParent == null)
        {
            throw new InvalidOperationException("nil current range node parent in update context");
        }
        if (nextParent == null)
        {
            throw new InvalidOperationException("nil next range node parent in update context");
        }
        if (commonParent == null)
        {
            throw new InvalidOperationException("nil common parent node in update context");
        }
        currentTokenSpan = cur;
        currentTokenParent = curParent;
        nextTokenSpan = next;
        nextTokenParent = nextParent;
        contextNode = commonParent;
        tokensAreOnSameLine = curStartLine == nextStartLine;

        // drop cached results
        contextNodeAllOnSameLine = Tristate.TSUnknown;
        nextNodeAllOnSameLine = Tristate.TSUnknown;
        contextNodeBlockIsOnOneLine = Tristate.TSUnknown;
        nextNodeBlockIsOnOneLine = Tristate.TSUnknown;
        _knownFacts = ContextFacts.None;
        _facts = ContextFacts.None;
    }

    private Tristate rangeIsOnOneLine(TextRange node) => CoreUtil.BoolToTristate(FormatUtil.rangeIsOnOneLine(node, SourceFile));

    private Tristate nodeIsOnOneLine(Node node) => rangeIsOnOneLine(FormatUtil.withTokenStart(node, SourceFile));

    private Tristate blockIsOnOneLine(Node node)
    {
        var openBrace = AstNavUtil.FindChildOfKind(node, Kind.OpenBraceToken, SourceFile);
        var closeBrace = AstNavUtil.FindChildOfKind(node, Kind.CloseBraceToken, SourceFile);
        if (openBrace != null && closeBrace != null)
        {
            var closeBraceStart = ScannerUtil.GetTokenPosOfNode(closeBrace, SourceFile, false);
            return rangeIsOnOneLine(new TextRange(openBrace.End(), closeBraceStart));
        }
        return Tristate.TSFalse;
    }

    public bool ContextNodeAllOnSameLine()
    {
        if (contextNodeAllOnSameLine == Tristate.TSUnknown)
        {
            contextNodeAllOnSameLine = nodeIsOnOneLine(contextNode);
        }
        return contextNodeAllOnSameLine == Tristate.TSTrue;
    }

    public bool NextNodeAllOnSameLine()
    {
        if (nextNodeAllOnSameLine == Tristate.TSUnknown)
        {
            nextNodeAllOnSameLine = nodeIsOnOneLine(nextTokenParent);
        }
        return nextNodeAllOnSameLine == Tristate.TSTrue;
    }

    public bool TokensAreOnSameLine() => tokensAreOnSameLine;

    public bool ContextNodeBlockIsOnOneLine()
    {
        if (contextNodeBlockIsOnOneLine == Tristate.TSUnknown)
        {
            contextNodeBlockIsOnOneLine = blockIsOnOneLine(contextNode);
        }
        return contextNodeBlockIsOnOneLine == Tristate.TSTrue;
    }

    public bool NextNodeBlockIsOnOneLine()
    {
        if (nextNodeBlockIsOnOneLine == Tristate.TSUnknown)
        {
            nextNodeBlockIsOnOneLine = blockIsOnOneLine(nextTokenParent);
        }
        return nextNodeBlockIsOnOneLine == Tristate.TSTrue;
    }
}

public static partial class FormatUtil
{
    internal static TextRange withTokenStart(Node loc, SourceFile file)
    {
        var startPos = ScannerUtil.GetTokenPosOfNode(loc, file, false);
        return new TextRange(startPos, loc.End());
    }
}
