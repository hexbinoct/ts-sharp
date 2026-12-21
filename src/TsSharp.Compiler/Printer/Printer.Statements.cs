// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (misc: template spans, semicolon class element;
// statements; declarations part 1)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.Printing.ListFormat;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Misc
    //

    internal void emitTemplateSpan(Node node)
    {
        var n = node.AsTemplateSpan();
        var state = enterNode(node);
        emitExpression(n.Expression, OperatorPrecedence.Comma);
        emitTemplateMiddleTail(n.Literal);
        exitNode(node, state);
    }

    internal void emitTemplateSpanNode(Node node)
    {
        emitTemplateSpan(node);
    }

    internal void emitSemicolonClassElement(Node node)
    {
        var state = enterNode(node);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    //
    // Statements
    //

    internal bool isEmptyBlock(Node block, NodeList statements)
    {
        return statements.Nodes.Length == 0 &&
            (currentSourceFile == null || PrinterUtil.rangeEndIsOnSameLineAsRangeStart(block.Loc, block.Loc, currentSourceFile));
    }

    internal void emitBlock(Node node)
    {
        var n = node.AsBlock();
        var state = enterNode(node);
        generateNames(node);
        emitToken(Kind.OpenBraceToken, node.Pos(), WriteKind.Punctuation, node);

        var format = !n.MultiLine && isEmptyBlock(node, n.Statements) || shouldEmitOnSingleLine(node)
            ? LFSingleLineBlockStatements
            : LFMultiLineBlockStatements;
        emitList(s_emitStatement, node, n.Statements, format);

        emitTokenEx(Kind.CloseBraceToken, n.Statements.End(), WriteKind.Punctuation, node, (format & LFMultiLine) != 0 ? tefIndentLeadingComments : tefNone);
        exitNode(node, state);
    }

    internal void emitVariableStatement(Node node)
    {
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        emitVariableDeclarationList(node.AsVariableStatement().DeclarationList);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitEmptyStatement(Node node, bool isEmbeddedStatement)
    {
        var state = enterNode(node);

        // While most trailing semicolons are possibly insignificant, an embedded "empty"
        // statement is significant and cannot be elided by a trailing-semicolon-omitting writer.
        if (isEmbeddedStatement)
        {
            writePunctuation(";");
        }
        else
        {
            writeTrailingSemicolon();
        }
        exitNode(node, state);
    }

    internal void emitExpressionStatement(Node node)
    {
        var expression = node.AsExpressionStatement().Expression;
        var state = enterNode(node);

        if (currentSourceFile != null && currentSourceFile.ScriptKind == ScriptKind.JSON)
        {
            // !!! In strada, this was handled by an undefined parenthesizerRule, so this is a hack.
            emitExpression(expression, OperatorPrecedence.Comma);
        }
        else if (PrinterUtil.isImmediatelyInvokedFunctionExpressionOrArrowFunction(expression))
        {
            // For IIFEs, parenthesize just the callee (not the whole call), matching TypeScript's
            // parenthesizeExpressionOfExpressionStatement which wraps the function/arrow in parens:
            //   (function() { })()  -- not (function() { }())
            emitIIFEWithParenthesizedCallee(expression);
        }
        else
        {
            switch (AstUtil.GetLeftmostExpression(expression, false /*stopAtCallExpression*/).Kind)
            {
                case Kind.FunctionExpression:
                case Kind.ObjectLiteralExpression:
                    emitExpression(expression, OperatorPrecedence.Parentheses);
                    break;
                default:
                    emitExpression(expression, OperatorPrecedence.Comma);
                    break;
            }
        }

        // Emit semicolon in non json files
        // or if json file that created synthesized expression(eg.define expression statement when --out and amd code generation)
        if (currentSourceFile == null ||
            currentSourceFile.ScriptKind != ScriptKind.JSON ||
            AstUtil.NodeIsSynthesized(expression))
        {
            writeTrailingSemicolon();
        }

        exitNode(node, state);
    }

    /// <summary>
    /// emitIIFEWithParenthesizedCallee emits a call expression that is an IIFE,
    /// wrapping just the callee in parens rather than the entire call expression.
    /// This matches TypeScript's parenthesizeExpressionOfExpressionStatement behavior:
    ///
    ///	(function() { })()   -- parens around callee only
    ///
    /// instead of:
    ///
    ///	(function() { }())   -- parens around entire call
    /// </summary>
    internal void emitIIFEWithParenthesizedCallee(Node node)
    {
        // Walk through PartiallyEmittedExpression wrappers to find the call
        var callNode = AstUtil.SkipPartiallyEmittedExpressions(node);
        var call = callNode.AsCallExpression();
        var state = enterNode(callNode);
        // Emit the callee wrapped in parens
        writePunctuation("(");
        emitExpression(call.Expression, OperatorPrecedence.Lowest);
        writePunctuation(")");
        emitTokenNode(call.QuestionDotToken);
        emitTypeArguments(callNode, call.TypeArguments);
        emitList(s_emitArgument, callNode, call.Arguments, LFCallExpressionArguments);
        exitNode(callNode, state);
    }

    internal void emitIfStatement(Node node)
    {
        var n = node.AsIfStatement();
        var state = enterNode(node);
        var pos = emitToken(Kind.IfKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, n.Expression.End(), WriteKind.Punctuation, node);
        emitEmbeddedStatement(node, n.ThenStatement);
        if (n.ElseStatement != null)
        {
            writeLineOrSpace(node, n.ThenStatement, n.ElseStatement);
            emitToken(Kind.ElseKeyword, n.ThenStatement.End(), WriteKind.Keyword, node);
            if (n.ElseStatement.Kind == Kind.IfStatement)
            {
                writeSpace();
                emitIfStatement(n.ElseStatement);
            }
            else
            {
                emitEmbeddedStatement(node, n.ElseStatement);
            }
        }
        exitNode(node, state);
    }

    internal void emitWhileClause(Node node, Node expression, int startPos)
    {
        var pos = emitToken(Kind.WhileKeyword, startPos, WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        emitExpression(expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, expression.End(), WriteKind.Punctuation, node);
    }

    internal void emitDoStatement(Node node)
    {
        var n = node.AsDoStatement();
        var state = enterNode(node);
        emitToken(Kind.DoKeyword, node.Pos(), WriteKind.Keyword, node);
        emitEmbeddedStatement(node, n.Statement);
        if (AstUtil.IsBlock(n.Statement) && !Options.PreserveSourceNewlines)
        {
            writeSpace();
        }
        else
        {
            writeLineOrSpace(node, n.Statement, n.Expression);
        }

        emitWhileClause(node, n.Expression, n.Statement.End());
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitWhileStatement(Node node)
    {
        var n = node.AsWhileStatement();
        var state = enterNode(node);
        emitWhileClause(node, n.Expression, node.Pos());
        emitEmbeddedStatement(node, n.Statement);
        exitNode(node, state);
    }

    internal void emitForInitializer(Node node)
    {
        if (node.Kind == Kind.VariableDeclarationList)
        {
            emitVariableDeclarationList(node);
        }
        else
        {
            emitExpression(node, OperatorPrecedence.Lowest);
        }
    }

    internal void emitForStatement(Node node)
    {
        var n = node.AsForStatement();
        var state = enterNode(node);
        var pos = emitToken(Kind.ForKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        pos = emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        if (n.Initializer != null)
        {
            emitForInitializer(n.Initializer);
            pos = n.Initializer.End();
        }
        pos = emitToken(Kind.SemicolonToken, pos, WriteKind.Punctuation, node);
        if (n.Condition != null)
        {
            writeSpace();
            emitExpression(n.Condition, OperatorPrecedence.Lowest);
            pos = n.Condition.End();
        }
        pos = emitToken(Kind.SemicolonToken, pos, WriteKind.Punctuation, node);
        if (n.Incrementor != null)
        {
            writeSpace();
            emitExpression(n.Incrementor, OperatorPrecedence.Lowest);
            pos = n.Incrementor.End();
        }
        emitToken(Kind.CloseParenToken, pos, WriteKind.Punctuation, node);
        emitEmbeddedStatement(node, n.Statement);
        exitNode(node, state);
    }

    internal void emitForInStatement(Node node)
    {
        var n = node.AsForInOrOfStatement();
        var state = enterNode(node);
        var pos = emitToken(Kind.ForKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        emitForInitializer(n.Initializer);
        writeSpace();
        emitToken(Kind.InKeyword, n.Initializer.End(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, n.Expression.End(), WriteKind.Punctuation, node);
        emitEmbeddedStatement(node, n.Statement);
        exitNode(node, state);
    }

    internal void emitForOfStatement(Node node)
    {
        var n = node.AsForInOrOfStatement();
        var state = enterNode(node);
        var openParenPos = emitToken(Kind.ForKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        if (n.AwaitModifier != null)
        {
            emitKeywordNode(n.AwaitModifier);
            writeSpace();
        }
        emitToken(Kind.OpenParenToken, openParenPos, WriteKind.Punctuation, node);
        emitForInitializer(n.Initializer);
        writeSpace();
        emitToken(Kind.OfKeyword, n.Initializer.End(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, n.Expression.End(), WriteKind.Punctuation, node);
        emitEmbeddedStatement(node, n.Statement);
        exitNode(node, state);
    }

    internal void emitContinueStatement(Node node)
    {
        var n = node.AsContinueStatement();
        var state = enterNode(node);
        emitToken(Kind.ContinueKeyword, node.Pos(), WriteKind.Keyword, node);
        if (n.Label != null)
        {
            writeSpace();
            emitLabelIdentifier(n.Label);
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitBreakStatement(Node node)
    {
        var n = node.AsBreakStatement();
        var state = enterNode(node);
        emitToken(Kind.BreakKeyword, node.Pos(), WriteKind.Keyword, node);
        if (n.Label != null)
        {
            writeSpace();
            emitLabelIdentifier(n.Label);
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitReturnStatement(Node node)
    {
        var n = node.AsReturnStatement();
        var state = enterNode(node);
        emitToken(Kind.ReturnKeyword, node.Pos(), WriteKind.Keyword, node);
        if (n.Expression != null)
        {
            writeSpace();
            emitExpressionNoASI(n.Expression, OperatorPrecedence.Lowest);
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitWithStatement(Node node)
    {
        var n = node.AsWithStatement();
        var state = enterNode(node);
        var pos = emitToken(Kind.WithKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, n.Expression.End(), WriteKind.Punctuation, node);
        emitEmbeddedStatement(node, n.Statement);
        exitNode(node, state);
    }

    internal void emitSwitchStatement(Node node)
    {
        var n = node.AsSwitchStatement();
        var state = enterNode(node);
        var pos = emitToken(Kind.SwitchKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.OpenParenToken, pos, WriteKind.Punctuation, node);
        emitExpression(n.Expression, OperatorPrecedence.Lowest);
        emitToken(Kind.CloseParenToken, n.Expression.End(), WriteKind.Punctuation, node);
        writeSpace();
        emitCaseBlock(n.CaseBlock);
        exitNode(node, state);
    }

    internal void emitLabeledStatement(Node node)
    {
        var n = node.AsLabeledStatement();
        var state = enterNode(node);
        emitLabelIdentifier(n.Label);
        emitToken(Kind.ColonToken, n.Label.End(), WriteKind.Punctuation, node);

        // TODO: use emitEmbeddedStatement rather than writeSpace/emitStatement here after Strada migration as it is
        //       more consistent with similar emit elsewhere. writeSpace/emitStatement is used here to reduce spurious
        //       diffs when testing the Strada migration.
        ////p.emitEmbeddedStatement(node.AsNode(), node.Statement)

        writeSpace();
        emitStatement(n.Statement);

        exitNode(node, state);
    }

    internal void emitThrowStatement(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.ThrowKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpressionNoASI(node.AsThrowStatement().Expression, OperatorPrecedence.Lowest);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitTryStatement(Node node)
    {
        var n = node.AsTryStatement();
        var state = enterNode(node);
        emitToken(Kind.TryKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitBlock(n.TryBlock);
        if (n.CatchClause != null)
        {
            writeLineOrSpace(node, n.TryBlock, n.CatchClause);
            emitCatchClause(n.CatchClause);
        }
        if (n.FinallyBlock != null)
        {
            writeLineOrSpace(node, n.CatchClause ?? n.TryBlock, n.FinallyBlock);
            emitToken(Kind.FinallyKeyword, (n.CatchClause ?? n.TryBlock).End(), WriteKind.Keyword, node);
            writeSpace();
            emitBlock(n.FinallyBlock);
        }
        exitNode(node, state);
    }

    internal void emitDebuggerStatement(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.DebuggerKeyword, node.Pos(), WriteKind.Keyword, node);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitNotEmittedStatement(Node node)
    {
        exitNode(node, enterNode(node));
    }

    internal void emitNotEmittedTypeElement(Node node)
    {
        exitNode(node, enterNode(node));
    }

    //
    // Declarations
    //

    internal void emitVariableDeclaration(Node node)
    {
        var n = node.AsVariableDeclaration();
        var state = enterNode(node);
        emitBindingName(node.Name());
        emitPunctuationNode(n.ExclamationToken);
        emitTypeAnnotation(n.Type);
        emitInitializer(n.Initializer, PrinterUtil.greatestEnd(node.Name().End(), n.Type, emitContext.GetTypeNode(node.Name())), node);
        exitNode(node, state);
    }

    internal void emitVariableDeclarationNode(Node node)
    {
        emitVariableDeclaration(node);
    }

    internal void emitVariableDeclarationList(Node node)
    {
        var state = enterNode(node);
        if (AstUtil.IsVarLet(node))
        {
            writeKeyword("let");
        }
        else if (AstUtil.IsVarConst(node))
        {
            writeKeyword("const");
        }
        else if (AstUtil.IsVarUsing(node))
        {
            writeKeyword("using");
        }
        else if (AstUtil.IsVarAwaitUsing(node))
        {
            writeKeyword("await");
            writeSpace();
            writeKeyword("using");
        }
        else
        {
            writeKeyword("var");
        }
        writeSpace();
        emitList(s_emitVariableDeclarationNode, node, node.AsVariableDeclarationList().Declarations, LFVariableDeclarationList);
        exitNode(node, state);
    }

    internal void emitFunctionDeclaration(Node node)
    {
        var n = node.AsFunctionDeclaration();
        var state = enterNode(node);
        generateNameIfNeeded(node.Name());
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("function");
        emitTokenNode(n.AsteriskToken);
        writeSpace();
        var name = node.Name();
        if (name != null)
        {
            emitIdentifierName(name);
        }
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        emitFunctionBodyNode(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitClassDeclaration(Node node)
    {
        var n = node.AsClassDeclaration();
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
}
