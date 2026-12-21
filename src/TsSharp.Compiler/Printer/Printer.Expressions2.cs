// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (expressions, part 2: conditional .. emitExpression)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.ListFormat;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    internal void emitConditionalExpression(Node node)
    {
        var n = node.AsConditionalExpression();
        var state = enterNode(node);
        var linesBeforeQuestion = getLinesBetweenNodes(node, n.Condition, n.QuestionToken);
        var linesAfterQuestion = getLinesBetweenNodes(node, n.QuestionToken, n.WhenTrue);
        var linesBeforeColon = getLinesBetweenNodes(node, n.WhenTrue, n.ColonToken);
        var linesAfterColon = getLinesBetweenNodes(node, n.ColonToken, n.WhenFalse);
        emitShortCircuitExpression(n.Condition);
        writeLinesAndIndent(linesBeforeQuestion, true /*writeSpaceIfNotIndenting*/);
        emitPunctuationNode(n.QuestionToken);
        writeLinesAndIndent(linesAfterQuestion, true /*writeSpaceIfNotIndenting*/);
        emitExpression(n.WhenTrue, OperatorPrecedence.Yield);
        decreaseIndentIf(linesAfterQuestion > 0);
        decreaseIndentIf(linesBeforeQuestion > 0);
        writeLinesAndIndent(linesBeforeColon, true /*writeSpaceIfNotIndenting*/);
        emitPunctuationNode(n.ColonToken);
        writeLinesAndIndent(linesAfterColon, true /*writeSpaceIfNotIndenting*/);
        emitExpression(n.WhenFalse, OperatorPrecedence.Yield);
        decreaseIndentIf(linesAfterColon > 0);
        decreaseIndentIf(linesBeforeColon > 0);
        exitNode(node, state);
    }

    internal void emitTemplateExpression(Node node)
    {
        var n = node.AsTemplateExpression();
        var state = enterNode(node);
        emitTemplateHead(n.Head);
        emitList(s_emitTemplateSpanNode, node, n.TemplateSpans, LFTemplateExpressionSpans);
        exitNode(node, state);
    }

    internal void emitYieldExpression(Node node)
    {
        var n = node.AsYieldExpression();
        var state = enterNode(node);
        emitToken(Kind.YieldKeyword, node.Pos(), WriteKind.Keyword, node);
        emitPunctuationNode(n.AsteriskToken);
        if (n.Expression != null)
        {
            writeSpace();
            emitExpressionNoASI(n.Expression, OperatorPrecedence.DisallowComma);
        }
        exitNode(node, state);
    }

    internal void emitSpreadElement(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.DotDotDotToken, node.Pos(), WriteKind.Punctuation, node);
        emitExpression(node.AsSpreadElement().Expression, OperatorPrecedence.DisallowComma);
        exitNode(node, state);
    }

    internal void emitClassExpression(Node node)
    {
        var n = node.AsClassExpression();
        var state = enterNode(node);
        generateNameIfNeeded(node.Name());

        var pos = emitModifierList(node, node.Modifiers(), true /*allowDecorators*/);
        emitToken(Kind.ClassKeyword, pos, WriteKind.Keyword, node);

        if (node.Name() != null)
        {
            writeSpace();
            emitIdentifierName(node.Name());
        }

        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);

        emitTypeParameters(node, n.TypeParameters);
        emitList(s_emitHeritageClauseNode, node, n.HeritageClauses, LFClassHeritageClauses);
        writeSpace();
        writePunctuation("{");
        pushNameGenerationScope(node);
        generateAllMemberNames(n.Members);
        emitList(s_emitClassElement, node, n.Members, LFClassMembers);
        popNameGenerationScope(node);
        writePunctuation("}");

        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitOmittedExpression(Node node)
    {
        exitNode(node, enterNode(node));
    }

    internal void emitExpressionWithTypeArguments(Node node)
    {
        var n = node.AsExpressionWithTypeArguments();
        var state = enterNode(node);
        emitExpression(n.Expression, OperatorPrecedence.Member);
        emitTypeArguments(node, n.TypeArguments);
        exitNode(node, state);
    }

    internal void emitAsExpression(Node node)
    {
        var n = node.AsAsExpression();
        var state = enterNode(node);
        emitExpression(n.Expression, OperatorPrecedence.Relational);
        writeSpace();
        writeKeyword("as");
        writeSpace();
        emitTypeNodeOutsideExtends(n.Type);
        exitNode(node, state);
    }

    internal void emitSatisfiesExpression(Node node)
    {
        var n = node.AsSatisfiesExpression();
        var state = enterNode(node);
        emitExpression(n.Expression, OperatorPrecedence.Relational);
        writeSpace();
        writeKeyword("satisfies");
        writeSpace();
        emitTypeNodeOutsideExtends(n.Type);
        exitNode(node, state);
    }

    internal void emitNonNullExpression(Node node)
    {
        var state = enterNode(node);
        emitExpression(node.AsNonNullExpression().Expression, OperatorPrecedence.Member);
        writeOperator("!");
        exitNode(node, state);
    }

    internal void emitMetaProperty(Node node)
    {
        var n = node.AsMetaProperty();
        var state = enterNode(node);
        var pos = emitToken(n.KeywordToken, node.Pos(), WriteKind.Punctuation, node);
        emitToken(Kind.DotToken, pos, WriteKind.Punctuation, node);
        emitIdentifierName(node.Name());
        exitNode(node, state);
    }

    private struct partiallyEmittedEntry
    {
        public Node node;
        public printerState state;
    }

    internal void emitPartiallyEmittedExpression(Node node)
    {
        // avoid reprinting parens for nested partially emitted expressions
        // PERF: Go uses a core.Stack of entries; a pooled ValueListBuilder-style local list is equivalent.
        var stack = new List<partiallyEmittedEntry>();
        while (true)
        {
            var state = enterNode(node);
            var emitFlags = emitContext.EmitFlags(node);
            var expression = node.AsPartiallyEmittedExpression().Expression;
            if ((emitFlags & EFNoLeadingComments) == 0 && node.Pos() != expression.Pos())
            {
                emitTrailingCommentsOfPosition(expression.Pos(), false /*prefixSpace*/, false /*forceNoNewline*/);
            }
            stack.Add(new partiallyEmittedEntry { node = node, state = state });
            if (!AstUtil.IsPartiallyEmittedExpression(expression))
            {
                break;
            }
            node = expression;
        }

        emitExpression(node.AsPartiallyEmittedExpression().Expression, OperatorPrecedence.Lowest);

        // unwind stack
        while (stack.Count > 0)
        {
            var entry = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            var emitFlags = emitContext.EmitFlags(node);
            var expression = node.AsPartiallyEmittedExpression().Expression;
            if ((emitFlags & EFNoTrailingComments) == 0 && node.End() != expression.End())
            {
                emitLeadingCommentsOfPosition(expression.End());
            }
            exitNode(node, entry.state);
            node = entry.node;
        }
    }

    internal bool commentWillEmitNewLine(CommentRange comment)
    {
        return comment.Kind == Kind.SingleLineCommentTrivia || comment.HasTrailingNewLine;
    }

    internal static bool syntheticLeadingCommentWillEmitNewLine(SynthesizedComment comment)
    {
        if (comment.Kind == Kind.SingleLineCommentTrivia || comment.HasLeadingNewLine || comment.HasTrailingNewLine)
        {
            return true;
        }
        // Go: strings.ContainsFunc(comment.Text, stringutil.IsLineBreak). UTF16: line breaks are BMP code units.
        foreach (var ch in comment.Text.AsSpan())
        {
            if (StringUtil.IsLineBreak(ch))
            {
                return true;
            }
        }
        return false;
    }

    internal bool hasSyntheticLeadingCommentIntroducingNewLine(Node node)
    {
        var comments = emitContext.GetSyntheticLeadingComments(node);
        if (comments != null)
        {
            foreach (var comment in comments)
            {
                if (syntheticLeadingCommentWillEmitNewLine(comment))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal bool willEmitLeadingNewLine(Node node)
    {
        if (currentSourceFile != null)
        {
            var hasLeadingCommentRanges = false;
            var hasNewLineComment = false;
            foreach (var comment in ScannerUtil.GetLeadingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), node.Pos()))
            {
                hasLeadingCommentRanges = true;
                if (commentWillEmitNewLine(comment))
                {
                    hasNewLineComment = true;
                }
            }
            if (hasLeadingCommentRanges)
            {
                var parseNode = emitContext.ParseNode(node);
                if (parseNode != null && AstUtil.IsParenthesizedExpression(parseNode.Parent))
                {
                    return true;
                }
            }
            if (hasNewLineComment)
            {
                return true;
            }
        }
        if (hasSyntheticLeadingCommentIntroducingNewLine(node))
        {
            return true;
        }
        if (AstUtil.IsPartiallyEmittedExpression(node))
        {
            var pee = node.AsPartiallyEmittedExpression();
            if (currentSourceFile != null && node.Pos() != pee.Expression.Pos())
            {
                foreach (var comment in ScannerUtil.GetTrailingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pee.Expression.Pos()))
                {
                    if (commentWillEmitNewLine(comment))
                    {
                        return true;
                    }
                }
            }
            return willEmitLeadingNewLine(pee.Expression);
        }
        return false;
    }

    /// <summary>
    /// parenthesizeExpressionForNoAsi wraps an expression in parens if we would emit a leading comment
    /// that would introduce a line separator between the node and its parent.
    /// </summary>
    internal Node parenthesizeExpressionForNoAsi(Node node)
    {
        if (!commentsDisabled)
        {
            if (node.Kind != Kind.PartiallyEmittedExpression && hasSyntheticLeadingCommentIntroducingNewLine(node))
            {
                return emitContext.Factory.NewParenthesizedExpression(node);
            }
            var factory = emitContext.Factory;
            switch (node.Kind)
            {
                case Kind.PartiallyEmittedExpression:
                {
                    if (willEmitLeadingNewLine(node))
                    {
                        var pee0 = node.AsPartiallyEmittedExpression();
                        var parseNode = emitContext.ParseNode(node);
                        if (parseNode != null && AstUtil.IsParenthesizedExpression(parseNode))
                        {
                            // If the original node was a parenthesized expression, restore it to preserve comment and source map emit
                            var parens = factory.NewParenthesizedExpression(pee0.Expression);
                            emitContext.SetOriginal(parens, node);
                            parens.Loc = parseNode.Loc;
                            return parens;
                        }
                        return factory.NewParenthesizedExpression(node);
                    }
                    var pee = node.AsPartiallyEmittedExpression();
                    return factory.UpdatePartiallyEmittedExpression(
                        pee,
                        parenthesizeExpressionForNoAsi(pee.Expression));
                }
                case Kind.PropertyAccessExpression:
                {
                    var pae = node.AsPropertyAccessExpression();
                    return factory.UpdatePropertyAccessExpression(
                        pae,
                        parenthesizeExpressionForNoAsi(pae.Expression),
                        pae.QuestionDotToken,
                        pae.Name(),
                        pae.Flags);
                }
                case Kind.ElementAccessExpression:
                {
                    var eae = node.AsElementAccessExpression();
                    return factory.UpdateElementAccessExpression(
                        eae,
                        parenthesizeExpressionForNoAsi(eae.Expression),
                        eae.QuestionDotToken,
                        eae.ArgumentExpression,
                        eae.Flags);
                }
                case Kind.CallExpression:
                {
                    var ce = node.AsCallExpression();
                    return factory.UpdateCallExpression(
                        ce,
                        parenthesizeExpressionForNoAsi(ce.Expression),
                        ce.QuestionDotToken,
                        ce.TypeArguments,
                        ce.Arguments,
                        ce.Flags);
                }
                case Kind.TaggedTemplateExpression:
                {
                    var tte = node.AsTaggedTemplateExpression();
                    return factory.UpdateTaggedTemplateExpression(
                        tte,
                        parenthesizeExpressionForNoAsi(tte.Tag),
                        tte.QuestionDotToken,
                        tte.TypeArguments,
                        tte.Template,
                        tte.Flags);
                }
                case Kind.PostfixUnaryExpression:
                {
                    var pue = node.AsPostfixUnaryExpression();
                    return factory.UpdatePostfixUnaryExpression(
                        pue,
                        parenthesizeExpressionForNoAsi(pue.Operand),
                        pue.Operator);
                }
                case Kind.BinaryExpression:
                {
                    var be = node.AsBinaryExpression();
                    return factory.UpdateBinaryExpression(
                        be,
                        be.Modifiers(),
                        parenthesizeExpressionForNoAsi(be.Left),
                        be.Type,
                        be.OperatorToken,
                        be.Right);
                }
                case Kind.ConditionalExpression:
                {
                    var ce = node.AsConditionalExpression();
                    return factory.UpdateConditionalExpression(
                        ce,
                        parenthesizeExpressionForNoAsi(ce.Condition),
                        ce.QuestionToken,
                        ce.WhenTrue,
                        ce.ColonToken,
                        ce.WhenFalse);
                }
                case Kind.AsExpression:
                {
                    var ae = node.AsAsExpression();
                    return factory.UpdateAsExpression(
                        ae,
                        parenthesizeExpressionForNoAsi(ae.Expression),
                        ae.Type);
                }
                case Kind.SatisfiesExpression:
                {
                    var se = node.AsSatisfiesExpression();
                    return factory.UpdateSatisfiesExpression(
                        se,
                        parenthesizeExpressionForNoAsi(se.Expression),
                        se.Type);
                }
                case Kind.NonNullExpression:
                {
                    var nne = node.AsNonNullExpression();
                    return factory.UpdateNonNullExpression(
                        nne,
                        parenthesizeExpressionForNoAsi(nne.Expression),
                        nne.Flags);
                }
            }
        }
        return node;
    }

    internal void emitExpressionNoASI(Node node, OperatorPrecedence precedence)
    {
        node = parenthesizeExpressionForNoAsi(node);
        emitExpression(node, precedence);
    }

    internal void emitExpression(Node node, OperatorPrecedence precedence)
    {
        var parens = AstUtil.GetExpressionPrecedence(AstUtil.SkipPartiallyEmittedExpressions(node)) < precedence;
        if (parens)
        {
            writePunctuation("(");
        }

        switch (node.Kind)
        {
            // Keywords
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
                emitTokenNode(node);
                break;
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.ImportKeyword:
                emitKeywordExpression(node);
                break;

            // Literals
            case Kind.NumericLiteral:
                emitNumericLiteral(node);
                break;
            case Kind.BigIntLiteral:
                emitBigIntLiteral(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            case Kind.RegularExpressionLiteral:
                emitRegularExpressionLiteral(node);
                break;
            case Kind.NoSubstitutionTemplateLiteral:
                emitNoSubstitutionTemplateLiteral(node);
                break;

            // Identifiers
            case Kind.Identifier:
                emitIdentifierReference(node);
                break;
            case Kind.PrivateIdentifier:
                emitPrivateIdentifier(node);
                break;

            // Expressions
            case Kind.ArrayLiteralExpression:
                emitArrayLiteralExpression(node);
                break;
            case Kind.ObjectLiteralExpression:
                emitObjectLiteralExpression(node);
                break;
            case Kind.PropertyAccessExpression:
                emitPropertyAccessExpression(node);
                break;
            case Kind.ElementAccessExpression:
                emitElementAccessExpression(node);
                break;
            case Kind.CallExpression:
                emitCallExpression(node);
                break;
            case Kind.NewExpression:
                emitNewExpression(node);
                break;
            case Kind.TaggedTemplateExpression:
                emitTaggedTemplateExpression(node);
                break;
            case Kind.TypeAssertionExpression:
                emitTypeAssertionExpression(node);
                break;
            case Kind.ParenthesizedExpression:
                emitParenthesizedExpression(node);
                break;
            case Kind.FunctionExpression:
                emitFunctionExpression(node);
                break;
            case Kind.ArrowFunction:
                emitArrowFunction(node);
                break;
            case Kind.DeleteExpression:
                emitDeleteExpression(node);
                break;
            case Kind.TypeOfExpression:
                emitTypeOfExpression(node);
                break;
            case Kind.VoidExpression:
                emitVoidExpression(node);
                break;
            case Kind.AwaitExpression:
                emitAwaitExpression(node);
                break;
            case Kind.PrefixUnaryExpression:
                emitPrefixUnaryExpression(node);
                break;
            case Kind.PostfixUnaryExpression:
                emitPostfixUnaryExpression(node);
                break;
            case Kind.BinaryExpression:
                emitBinaryExpression(node);
                break;
            case Kind.ConditionalExpression:
                emitConditionalExpression(node);
                break;
            case Kind.TemplateExpression:
                emitTemplateExpression(node);
                break;
            case Kind.YieldExpression:
                emitYieldExpression(node);
                break;
            case Kind.SpreadElement:
                emitSpreadElement(node);
                break;
            case Kind.ClassExpression:
                emitClassExpression(node);
                break;
            case Kind.OmittedExpression:
                emitOmittedExpression(node);
                break;
            case Kind.AsExpression:
                emitAsExpression(node);
                break;
            case Kind.NonNullExpression:
                emitNonNullExpression(node);
                break;
            case Kind.ExpressionWithTypeArguments:
                emitExpressionWithTypeArguments(node);
                break;
            case Kind.SatisfiesExpression:
                emitSatisfiesExpression(node);
                break;
            case Kind.MetaProperty:
                emitMetaProperty(node);
                break;
            case Kind.SyntheticExpression:
                throw new InvalidOperationException("SyntheticExpression should never be printed.");

            // JSX
            case Kind.JsxElement:
                emitJsxElement(node);
                break;
            case Kind.JsxSelfClosingElement:
                emitJsxSelfClosingElement(node);
                break;
            case Kind.JsxFragment:
                emitJsxFragment(node);
                break;

            // Synthesized list
            case Kind.SyntaxList:
                throw new InvalidOperationException("SyntaxList should not be printed");

            // Transformation nodes
            case Kind.NotEmittedStatement:
                return;
            case Kind.PartiallyEmittedExpression:
                emitPartiallyEmittedExpression(node);
                break;
            case Kind.SyntheticReferenceExpression:
                throw new InvalidOperationException("SyntheticReferenceExpression should not be printed");

            default:
                throw new InvalidOperationException("unexpected Expression: " + node.Kind.String());
        }

        if (parens)
        {
            writePunctuation(")");
        }
    }
}
