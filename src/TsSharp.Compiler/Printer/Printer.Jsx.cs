// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (JSX, clauses, property assignments, enum, JSDoc,
// top-level nodes)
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
    //
    // JSX
    //

    internal void emitJsxElement(Node node)
    {
        var n = node.AsJsxElement();
        var state = enterNode(node);
        emitJsxOpeningElement(n.OpeningElement);
        emitList(s_emitJsxChild, node, n.Children, LFJsxElementOrFragmentChildren);
        emitJsxClosingElement(n.ClosingElement);
        exitNode(node, state);
    }

    internal void emitJsxSelfClosingElement(Node node)
    {
        var n = node.AsJsxSelfClosingElement();
        var state = enterNode(node);
        writePunctuation("<");
        emitJsxTagName(n.TagName);
        emitTypeArguments(node, n.TypeArguments);
        writeSpace();
        emitJsxAttributes(n.Attributes);
        writePunctuation("/>");
        exitNode(node, state);
    }

    internal void emitJsxFragment(Node node)
    {
        var n = node.AsJsxFragment();
        var state = enterNode(node);
        emitJsxOpeningFragment(n.OpeningFragment);
        emitList(s_emitJsxChild, node, n.Children, LFJsxElementOrFragmentChildren);
        emitJsxClosingFragment(n.ClosingFragment);
        exitNode(node, state);
    }

    internal void emitJsxOpeningElement(Node node)
    {
        var n = node.AsJsxOpeningElement();
        var state = enterNode(node);
        writePunctuation("<");
        var indented = writeLineSeparatorsAndIndentBefore(n.TagName, node);
        emitJsxTagName(n.TagName);
        emitTypeArguments(node, n.TypeArguments);
        var properties = n.Attributes.Properties();
        if (properties != null && properties.Length > 0)
        {
            writeSpace();
        }
        emitJsxAttributes(n.Attributes);
        writeLineSeparatorsAfter(n.Attributes, node);
        decreaseIndentIf(indented);
        writePunctuation(">");
        exitNode(node, state);
    }

    internal void emitJsxClosingElement(Node node)
    {
        var state = enterNode(node);
        writePunctuation("</");
        emitJsxTagName(node.AsJsxClosingElement().TagName);
        writePunctuation(">");
        exitNode(node, state);
    }

    internal void emitJsxOpeningFragment(Node node)
    {
        var state = enterNode(node);
        writePunctuation("<");
        writePunctuation(">");
        exitNode(node, state);
    }

    internal void emitJsxClosingFragment(Node node)
    {
        var state = enterNode(node);
        writePunctuation("</");
        writePunctuation(">");
        exitNode(node, state);
    }

    internal void emitJsxText(Node node)
    {
        var state = enterNode(node);
        // TODO(rbuckton): Should this be using `getLiteralTextOfNode` instead?
        writeLiteral(node.AsJsxText().Text);
        exitNode(node, state);
    }

    internal void emitJsxAttributes(Node node)
    {
        var state = enterNode(node);
        emitList(s_emitJsxAttributeLike, node, node.AsJsxAttributes().Properties, LFJsxElementAttributes);
        exitNode(node, state);
    }

    internal void emitJsxAttribute(Node node)
    {
        var n = node.AsJsxAttribute();
        var state = enterNode(node);
        emitJsxAttributeName(node.Name());
        if (n.Initializer != null)
        {
            writePunctuation("=");
            emitJsxAttributeValue(n.Initializer);
        }
        exitNode(node, state);
    }

    internal void emitJsxSpreadAttribute(Node node)
    {
        var state = enterNode(node);
        writePunctuation("{...");
        emitExpression(node.AsJsxSpreadAttribute().Expression, OperatorPrecedence.Lowest);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitJsxAttributeLike(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JsxAttribute:
                emitJsxAttribute(node);
                break;
            case Kind.JsxSpreadAttribute:
                emitJsxSpreadAttribute(node);
                break;
            default:
                throw new InvalidOperationException("unhandled JsxAttributeLike: " + node.Kind.String());
        }
    }

    internal void emitJsxExpression(Node node)
    {
        var n = node.AsJsxExpression();
        var state = enterNode(node);
        if (n.Expression != null || !commentsDisabled && !AstUtil.NodeIsSynthesized(node) && hasCommentsAtPosition(node.Pos()))
        {
            // preserve empty expressions if they contain comments!
            var indented = currentSourceFile != null && !AstUtil.NodeIsSynthesized(node) && PrinterUtil.GetLinesBetweenPositions(currentSourceFile, node.Pos(), node.End()) != 0;
            increaseIndentIf(indented);
            var end = emitToken(Kind.OpenBraceToken, node.Pos(), WriteKind.Punctuation, node);
            emitTokenNode(n.DotDotDotToken);
            if (n.Expression != null)
            {
                emitExpression(n.Expression, OperatorPrecedence.DisallowComma);
            }
            emitToken(Kind.CloseBraceToken, PrinterUtil.greatestEnd(end, n.Expression, n.DotDotDotToken), WriteKind.Punctuation, node);
            decreaseIndentIf(indented);
        }
        exitNode(node, state);
    }

    internal void emitJsxNamespacedName(Node node)
    {
        var n = node.AsJsxNamespacedName();
        var state = enterNode(node);
        emitIdentifierName(n.Namespace);
        writePunctuation(":");
        emitIdentifierName(node.Name());
        exitNode(node, state);
    }

    internal void emitJsxChild(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JsxText:
                emitJsxText(node);
                break;
            case Kind.JsxExpression:
                emitJsxExpression(node);
                break;
            case Kind.JsxElement:
                emitJsxElement(node);
                break;
            case Kind.JsxSelfClosingElement:
                emitJsxSelfClosingElement(node);
                break;
            case Kind.JsxFragment:
                emitJsxFragment(node);
                break;
            default:
                throw new InvalidOperationException("unhandled JsxChild: " + node.Kind.String());
        }
    }

    internal void emitJsxTagName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierReference(node);
                break;
            case Kind.ThisKeyword:
                emitKeywordExpression(node);
                break;
            case Kind.JsxNamespacedName:
                emitJsxNamespacedName(node);
                break;
            case Kind.PropertyAccessExpression:
                emitPropertyAccessExpression(node);
                break;
            default:
                throw new InvalidOperationException("unhandled JsxTagName: " + node.Kind.String());
        }
    }

    internal void emitJsxAttributeName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.JsxNamespacedName:
                emitJsxNamespacedName(node);
                break;
            default:
                throw new InvalidOperationException("unhandled JsxAttributeName: " + node.Kind.String());
        }
    }

    internal void emitJsxAttributeValue(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            case Kind.JsxExpression:
                emitJsxExpression(node);
                break;
            case Kind.JsxElement:
                emitJsxElement(node);
                break;
            case Kind.JsxSelfClosingElement:
                emitJsxSelfClosingElement(node);
                break;
            case Kind.JsxFragment:
                emitJsxFragment(node);
                break;
            default:
                emitExpression(node, OperatorPrecedence.Lowest);
                break;
        }
    }

    //
    // Clauses
    //

    internal void emitCaseOrDefaultClauseStatements(Node node, int colonPos)
    {
        var statements = node.StatementList();
        var emitAsSingleStatement = statements.Nodes.Length == 1 &&
            // treat synthesized nodes as located on the same line for emit purposes
            (currentSourceFile == null ||
                AstUtil.NodeIsSynthesized(node) ||
                AstUtil.NodeIsSynthesized(statements.Nodes[0]) ||
                PrinterUtil.RangeStartPositionsAreOnSameLine(node.Loc, statements.Nodes[0].Loc, currentSourceFile));

        var format = LFCaseOrDefaultClauseStatements;
        if (emitAsSingleStatement)
        {
            // When emitting as a single statement, use writeToken (no comments) for the colon
            // to avoid duplicating trailing comments that will be picked up by the statement list.
            writeTokenText(Kind.ColonToken, WriteKind.Punctuation, colonPos);
            writeSpace();
            format &= ~(LFMultiLine | LFIndented);
        }
        else
        {
            emitToken(Kind.ColonToken, colonPos, WriteKind.Punctuation, node);
        }

        emitList(s_emitStatement, node, statements, format);
    }

    internal void emitCaseClause(Node node)
    {
        var n = node.AsCaseClause();
        var state = enterNode(node);
        emitToken(Kind.CaseKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitCaseOrDefaultClauseStatements(node, n.Expression.End());
        exitNode(node, state);
    }

    internal void emitDefaultClause(Node node)
    {
        var state = enterNode(node);
        var pos = emitToken(Kind.DefaultKeyword, node.Pos(), WriteKind.Keyword, node);
        emitCaseOrDefaultClauseStatements(node, pos);
        exitNode(node, state);
    }

    internal void emitCaseOrDefaultClauseNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.CaseClause:
                emitCaseClause(node);
                break;
            case Kind.DefaultClause:
                emitDefaultClause(node);
                break;
            default:
                throw new InvalidOperationException("unhandled CaseOrDefaultClause: " + node.Kind.String());
        }
    }

    internal void emitHeritageClause(Node node)
    {
        var n = node.AsHeritageClause();
        var state = enterNode(node);
        writeSpace();
        emitToken(n.Token, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitList(s_emitHeritageClauseElement, node, n.Types, LFHeritageClauseTypes);
        exitNode(node, state);
    }

    internal void emitHeritageClauseElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ExpressionWithTypeArguments:
                emitExpressionWithTypeArguments(node);
                break;
            case Kind.TypeReference:
                emitTypeReference(node);
                break;
            default:
                throw new InvalidOperationException("unhandled HeritageClauseElement: " + node.Kind.String());
        }
    }

    internal void emitHeritageClauseNode(Node node)
    {
        emitHeritageClause(node);
    }

    internal void emitCatchClause(Node node)
    {
        var n = node.AsCatchClause();
        var state = enterNode(node);
        var openParenPos = emitToken(Kind.CatchKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();

        if (n.VariableDeclaration != null)
        {
            emitToken(Kind.OpenParenToken, openParenPos, WriteKind.Punctuation, node);
            emitVariableDeclaration(n.VariableDeclaration);
            emitToken(Kind.CloseParenToken, n.VariableDeclaration.End(), WriteKind.Punctuation, node);
            writeSpace();
        }

        emitBlock(n.Block);
        exitNode(node, state);
    }

    //
    // Property assignments
    //

    internal void emitPropertyAssignment(Node node)
    {
        var n = node.AsPropertyAssignment();
        var state = enterNode(node);
        emitPropertyName(node.Name());
        writePunctuation(":");
        writeSpace();
        // This is to ensure that we emit comment in the following case:
        //      For example:
        //          obj = {
        //              id: /*comment1*/ ()=>void
        //          }
        // "comment1" is not considered to be leading comment for node.initializer
        // but rather a trailing comment on the previous node.
        var initializer = n.Initializer;
        if ((emitContext.EmitFlags(initializer) & EFNoLeadingComments) == 0)
        {
            var commentRange = emitContext.CommentRange(initializer);
            emitTrailingComments(commentRange.Pos, commentSeparator.After);
        }
        emitExpression(initializer, OperatorPrecedence.DisallowComma);
        exitNode(node, state);
    }

    internal void emitShorthandPropertyAssignment(Node node)
    {
        var n = node.AsShorthandPropertyAssignment();
        var state = enterNode(node);
        emitPropertyName(node.Name());
        if (n.ObjectAssignmentInitializer != null)
        {
            writeSpace();
            writePunctuation("=");
            writeSpace();
            emitExpression(n.ObjectAssignmentInitializer, OperatorPrecedence.DisallowComma);
        }
        exitNode(node, state);
    }

    internal void emitSpreadAssignment(Node node)
    {
        var n = node.AsSpreadAssignment();
        var state = enterNode(node);
        if (n.Expression != null)
        {
            emitToken(Kind.DotDotDotToken, node.Pos(), WriteKind.Punctuation, node);
            emitExpression(n.Expression, OperatorPrecedence.DisallowComma);
        }
        exitNode(node, state);
    }

    //
    // Enum
    //

    internal void emitEnumMember(Node node)
    {
        var state = enterNode(node);
        emitPropertyName(node.Name());
        emitInitializer(node.AsEnumMember().Initializer, node.Name().End(), node);
        exitNode(node, state);
    }

    internal void emitEnumMemberNode(Node node)
    {
        emitEnumMember(node);
    }

    //
    // JSDoc
    //

    internal void emitJSDocNode(Node node)
    {
        // !!!
        throw new InvalidOperationException("not implemented");
    }

    //
    // Top-level nodes
    //

    internal void emitShebangIfNeeded(SourceFile node)
    {
        if (AstUtil.NodeIsSynthesized(node.AsNode()))
        {
            return;
        }
        var shebang = ScannerUtil.GetShebang(node.Text());
        if (shebang != "")
        {
            writeComment(shebang);
            writeLine();
        }
    }

    internal int emitPrologueDirectives(NodeList statements)
    {
        var nodes = statements.Nodes;
        for (var i = 0; i < nodes.Length; i++)
        {
            var statement = nodes[i];
            if (AstUtil.IsPrologueDirective(statement))
            {
                writeLine();
                emitStatement(statement);
            }
            else
            {
                return i;
            }
        }
        return nodes.Length;
    }

    internal bool emitHelpers(Node node)
    {
        var helpersEmitted = false;
        var sourceFile = currentSourceFile;
        var shouldSkip = Options.NoEmitHelpers || (sourceFile != null && emitContext.HasRecordedExternalHelpers(sourceFile));
        var source = emitContext.GetEmitHelpers(node);
        if (source != null && source.Count > 0)
        {
            var helpers = source.ToArray();
            GoSort.SortStableFunc<EmitHelper>(helpers, PrinterUtil.compareEmitHelpers);
            foreach (var helper in helpers)
            {
                if (!helper.Scoped)
                {
                    // Skip the helper if it can be skipped and the noEmitHelpers compiler
                    // option is set, or if it can be imported and the importHelpers compiler
                    // option is set.
                    if (shouldSkip)
                    {
                        continue;
                    }
                }
                if (helper.TextCallback != null)
                {
                    writeLines(helper.TextCallback(makeFileLevelOptimisticUniqueName));
                }
                else
                {
                    writeLines(helper.Text);
                }
                helpersEmitted = true;
            }
        }

        return helpersEmitted;
    }

    internal void emitSourceFile(SourceFile node)
    {
        var savedCurrentSourceFile = currentSourceFile;
        var savedCommentsDisabled = commentsDisabled;
        currentSourceFile = node;

        writeLine();

        pushNameGenerationScope(node.AsNode());
        generateAllNames(node.Statements);

        var index = 0;
        commentState? state;
        if (node.ScriptKind != ScriptKind.JSON)
        {
            emitShebangIfNeeded(node);
            index = emitPrologueDirectives(node.Statements);
            if (!writer.IsAtStartOfLine())
            {
                writeLine();
            }
            state = emitDetachedCommentsBeforeStatementList(node.AsNode(), node.Statements.Loc);
            emitHelpers(node.AsNode());
            if (node.IsDeclarationFile)
            {
                emitTripleSlashDirectives(node);
            }
        }
        else
        {
            state = emitDetachedCommentsBeforeStatementList(node.AsNode(), node.Statements.Loc);
        }

        // !!! Emit triple-slash directives
        emitListRange(
            s_emitStatement,
            node.AsNode(),
            node.Statements,
            LFMultiLine,
            index,
            -1 /*count*/);
        popNameGenerationScope(node.AsNode());
        emitDetachedCommentsAfterStatementList(node.AsNode(), node.Statements.Loc, state);
        currentSourceFile = savedCurrentSourceFile;
        commentsDisabled = savedCommentsDisabled;
    }

    internal void emitTripleSlashDirectives(SourceFile node)
    {
        emitDirective("path", node.ReferencedFiles);
        emitDirective("types", node.TypeReferenceDirectives);
        emitDirective("lib", node.LibReferenceDirectives);
    }

    internal void emitDirective(string kind, List<FileReference> refs)
    {
        if (refs == null)
        {
            return;
        }
        foreach (var @ref in refs)
        {
            var resolutionMode = "";
            if (@ref.ResolutionMode != ResolutionMode.None)
            {
                resolutionMode = "resolution-mode=\"" + (@ref.ResolutionMode == ResolutionMode.ESM ? "import" : "require") + "\" ";
            }
            writeComment("/// <reference " + kind + "=\"" + @ref.FileName + "\" " + resolutionMode + (@ref.Preserve ? "preserve=\"true\" " : "") + "/>");
            writeLine();
        }
    }
}
