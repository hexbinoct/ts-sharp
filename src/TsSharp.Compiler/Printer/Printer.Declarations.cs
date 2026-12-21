// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (declarations part 2, imports/exports, embedded
// statements, emitStatement, module references)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.ListFormat;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    internal void emitInterfaceDeclaration(Node node)
    {
        var n = node.AsInterfaceDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("interface");
        writeSpace();
        emitBindingIdentifier(node.Name());
        emitTypeParameters(node, n.TypeParameters);
        emitList(s_emitHeritageClauseNode, node, n.HeritageClauses, LFHeritageClauses);
        writeSpace();
        writePunctuation("{");
        pushNameGenerationScope(node);
        generateAllMemberNames(n.Members);
        emitList(s_emitTypeElement, node, n.Members, LFInterfaceMembers);
        popNameGenerationScope(node);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitTypeAliasDeclaration(Node node)
    {
        var n = node.AsTypeAliasDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("type");
        writeSpace();
        emitBindingIdentifier(node.Name());
        emitTypeParameters(node, n.TypeParameters);
        writeSpace();
        writePunctuation("=");
        writeSpace();
        emitTypeNodeOutsideExtends(n.Type);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitEnumDeclaration(Node node)
    {
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("enum");
        writeSpace();
        emitBindingIdentifier(node.Name());
        writeSpace();
        writePunctuation("{");
        emitList(s_emitEnumMemberNode, node, node.AsEnumDeclaration().Members, LFEnumMembers);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitModuleDeclaration(Node node)
    {
        var n = node.AsModuleDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        if (n.Keyword != Kind.GlobalKeyword)
        {
            writeKeyword(n.Keyword == Kind.NamespaceKeyword ? "namespace" : "module");
            writeSpace();
        }
        emitModuleName(node.Name());
        var body = n.Body;
        while (body != null && AstUtil.IsModuleDeclaration(body))
        {
            var module = body.AsModuleDeclaration();
            writePunctuation(".");
            emitNestedModuleName(body.Name());
            body = module.Body;
        }
        if (n.Attributes != null)
        {
            writeSpace();
            writeKeyword("with");
            writeSpace();
            emitTypeNode(n.Attributes, TypePrecedence.NonArray);
        }
        if (body == null)
        {
            writeTrailingSemicolon();
        }
        else
        {
            writeSpace();
            emitModuleBlock(body);
        }
        exitNode(node, state);
    }

    internal void emitModuleBlock(Node node)
    {
        var n = node.AsModuleBlock();
        var state = enterNode(node);
        generateNames(node);
        emitToken(Kind.OpenBraceToken, node.Pos(), WriteKind.Punctuation, node);
        var format = isEmptyBlock(node, n.Statements) || shouldEmitOnSingleLine(node)
            ? LFSingleLineBlockStatements
            : LFMultiLineBlockStatements;
        emitList(s_emitStatement, node, n.Statements, format);
        emitTokenEx(Kind.CloseBraceToken, n.Statements.End(), WriteKind.Punctuation, node, (format & LFMultiLine) != 0 ? tefIndentLeadingComments : tefNone);
        exitNode(node, state);
    }

    internal void emitCaseBlock(Node node)
    {
        var n = node.AsCaseBlock();
        var state = enterNode(node);
        emitToken(Kind.OpenBraceToken, node.Pos(), WriteKind.Punctuation, node);
        emitList(s_emitCaseOrDefaultClauseNode, node, n.Clauses, LFCaseBlockClauses);
        emitTokenEx(Kind.CloseBraceToken, n.Clauses.End(), WriteKind.Punctuation, node, tefIndentLeadingComments);
        exitNode(node, state);
    }

    internal void emitImportEqualsDeclaration(Node node)
    {
        var n = node.AsImportEqualsDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        var pos = emitToken(Kind.ImportKeyword, PrinterUtil.greatestEnd(node.Pos(), node.Modifiers()), WriteKind.Keyword, node);
        writeSpace();
        if (n.IsTypeOnly)
        {
            emitToken(Kind.TypeKeyword, pos, WriteKind.Keyword, node);
            writeSpace();
        }
        emitBindingIdentifier(node.Name());
        writeSpace();
        emitToken(Kind.EqualsToken, node.Name().End(), WriteKind.Punctuation, node);
        writeSpace();
        emitModuleReference(n.ModuleReference);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitModuleReference(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierReference(node);
                break;
            case Kind.QualifiedName:
                emitQualifiedName(node);
                break;
            case Kind.ExternalModuleReference:
                emitExternalModuleReference(node);
                break;
            default:
                throw new InvalidOperationException("unhandled ModuleReference: " + node.Kind.String());
        }
    }

    internal void emitImportDeclaration(Node node)
    {
        var n = node.AsImportDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        emitToken(Kind.ImportKeyword, PrinterUtil.greatestEnd(node.Pos(), node.Modifiers()), WriteKind.Keyword, node);
        writeSpace();
        if (n.ImportClause != null)
        {
            emitImportClause(n.ImportClause);
            writeSpace();
            emitToken(Kind.FromKeyword, n.ImportClause.End(), WriteKind.Keyword, node);
            writeSpace();
        }
        emitExpression(n.ModuleSpecifier, OperatorPrecedence.Lowest);
        if (n.Attributes != null)
        {
            writeSpace();
            emitImportAttributes(n.Attributes);
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitImportClause(Node node)
    {
        var n = node.AsImportClause();
        var state = enterNode(node);
        if (n.PhaseModifier != Kind.Unknown)
        {
            emitToken(n.PhaseModifier, node.Pos(), WriteKind.Keyword, node);
            writeSpace();
        }
        var name = node.Name();
        if (name != null)
        {
            emitBindingIdentifier(node.Name());
            if (n.NamedBindings != null)
            {
                emitToken(Kind.CommaToken, name.End(), WriteKind.Punctuation, node);
                writeSpace();
            }
        }
        emitNamedImportBindings(n.NamedBindings);
        exitNode(node, state);
    }

    internal void emitNamespaceImport(Node node)
    {
        var state = enterNode(node);
        var pos = emitToken(Kind.AsteriskToken, node.Pos(), WriteKind.Punctuation, node);
        writeSpace();
        emitToken(Kind.AsKeyword, pos, WriteKind.Keyword, node);
        writeSpace();
        emitBindingIdentifier(node.Name());
        exitNode(node, state);
    }

    internal void emitNamedImports(Node node)
    {
        var state = enterNode(node);
        writePunctuation("{");
        emitList(s_emitImportSpecifierNode, node, node.AsNamedImports().Elements, LFNamedImportsOrExportsElements);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitNamedImportBindings(Node node)
    {
        if (node == null)
        {
            return;
        }
        switch (node.Kind)
        {
            case Kind.NamespaceImport:
                emitNamespaceImport(node);
                break;
            case Kind.NamedImports:
                emitNamedImports(node);
                break;
            default:
                throw new InvalidOperationException("unhandled NamedImportBindings: " + node.Kind.String());
        }
    }

    internal void emitImportSpecifier(Node node)
    {
        var n = node.AsImportSpecifier();
        var state = enterNode(node);
        if (n.IsTypeOnly)
        {
            writeKeyword("type");
            writeSpace();
        }
        if (n.PropertyName != null)
        {
            emitModuleExportName(n.PropertyName);
            writeSpace();
            emitToken(Kind.AsKeyword, n.PropertyName.End(), WriteKind.Keyword, node);
            writeSpace();
        }
        emitBindingIdentifier(node.Name());
        exitNode(node, state);
    }

    internal void emitImportSpecifierNode(Node node)
    {
        emitImportSpecifier(node);
    }

    internal void emitExportAssignment(Node node)
    {
        var n = node.AsExportAssignment();
        var state = enterNode(node);
        var nextPos = emitToken(Kind.ExportKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        if (n.IsExportEquals)
        {
            emitToken(Kind.EqualsToken, nextPos, WriteKind.Operator, node);
        }
        else
        {
            emitToken(Kind.DefaultKeyword, nextPos, WriteKind.Keyword, node);
        }
        writeSpace();
        if (n.IsExportEquals)
        {
            emitExpression(n.Expression, OperatorPrecedence.Assignment);
        }
        else
        {
            // parenthesize `class` and `function` expressions so as not to conflict with exported `class` and `function` declarations
            var expr = AstUtil.GetLeftmostExpression(n.Expression, false /*stopAtCallExpressions*/);
            if (AstUtil.IsClassExpression(expr) || AstUtil.IsFunctionExpression(expr))
            {
                emitExpression(n.Expression, OperatorPrecedence.Parentheses);
            }
            else
            {
                emitExpression(n.Expression, OperatorPrecedence.Assignment);
            }
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitExportDeclaration(Node node)
    {
        var n = node.AsExportDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        var pos = emitToken(Kind.ExportKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        if (n.IsTypeOnly)
        {
            pos = emitToken(Kind.TypeKeyword, pos, WriteKind.Keyword, node);
            writeSpace();
        }
        if (n.ExportClause != null)
        {
            emitNamedExportBindings(n.ExportClause);
        }
        else
        {
            pos = emitToken(Kind.AsteriskToken, pos, WriteKind.Punctuation, node);
        }
        if (n.ModuleSpecifier != null)
        {
            writeSpace();
            emitToken(Kind.FromKeyword, PrinterUtil.greatestEnd(pos, n.ExportClause), WriteKind.Keyword, node);
            writeSpace();
            emitExpression(n.ModuleSpecifier, OperatorPrecedence.Lowest);
        }
        if (n.Attributes != null)
        {
            writeSpace();
            emitImportAttributes(n.Attributes);
        }
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitImportAttributes(Node node)
    {
        var n = node.AsImportAttributes();
        var state = enterNode(node);
        emitToken(n.Token, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitList(s_emitImportAttributeNode, node, n.Attributes, LFImportAttributes);
        exitNode(node, state);
    }

    internal void emitImportAttribute(Node node)
    {
        var n = node.AsImportAttribute();
        var state = enterNode(node);
        emitImportAttributeName(node.Name());
        writePunctuation(":");
        writeSpace();
        var value = n.Value;
        if ((emitContext.EmitFlags(n.Value) & EFNoLeadingComments) == 0)
        {
            var commentRange = emitContext.CommentRange(value);
            emitTrailingComments(commentRange.Pos, commentSeparator.After);
        }
        emitExpression(value, OperatorPrecedence.DisallowComma);
        exitNode(node, state);
    }

    internal void emitImportAttributeNode(Node node)
    {
        emitImportAttribute(node);
    }

    internal void emitNamespaceExportDeclaration(Node node)
    {
        var state = enterNode(node);
        var pos = emitToken(Kind.ExportKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        pos = emitToken(Kind.AsKeyword, pos, WriteKind.Keyword, node);
        writeSpace();
        emitToken(Kind.NamespaceKeyword, pos, WriteKind.Keyword, node);
        writeSpace();
        emitBindingIdentifier(node.Name());
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitNamespaceExport(Node node)
    {
        var state = enterNode(node);
        var pos = emitToken(Kind.AsteriskToken, node.Pos(), WriteKind.Punctuation, node);
        writeSpace();
        emitToken(Kind.AsKeyword, pos, WriteKind.Keyword, node);
        writeSpace();
        emitModuleExportName(node.Name());
        exitNode(node, state);
    }

    internal void emitNamedExports(Node node)
    {
        var state = enterNode(node);
        writePunctuation("{");
        emitList(s_emitExportSpecifierNode, node, node.AsNamedExports().Elements, LFNamedImportsOrExportsElements);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitNamedExportBindings(Node node)
    {
        switch (node.Kind)
        {
            case Kind.NamespaceExport:
                emitNamespaceExport(node);
                break;
            case Kind.NamedExports:
                emitNamedExports(node);
                break;
            default:
                throw new InvalidOperationException("unhandled NamedExportBindings: " + node.Kind.String());
        }
    }

    internal void emitExportSpecifier(Node node)
    {
        var n = node.AsExportSpecifier();
        var state = enterNode(node);
        if (n.IsTypeOnly)
        {
            writeKeyword("type");
            writeSpace();
        }
        if (n.PropertyName != null)
        {
            emitModuleExportName(n.PropertyName);
            writeSpace();
            emitToken(Kind.AsKeyword, n.PropertyName.End(), WriteKind.Keyword, node);
            writeSpace();
        }
        emitModuleExportName(node.Name());
        exitNode(node, state);
    }

    internal void emitExportSpecifierNode(Node node)
    {
        emitExportSpecifier(node);
    }

    internal void emitEmbeddedStatement(Node parentNode, Node node)
    {
        if (AstUtil.IsBlock(node) ||
            shouldEmitOnSingleLine(parentNode) ||
            Options.PreserveSourceNewlines && getLeadingLineTerminatorCount(parentNode, node, LFNone) == 0)
        {
            writeSpace();
            emitStatement(node);
        }
        else
        {
            writeLine();
            increaseIndent();
            if (node.Kind == Kind.EmptyStatement)
            {
                emitEmptyStatement(node, true /*isEmbeddedStatement*/);
            }
            else
            {
                emitStatement(node);
            }
            decreaseIndent();
        }
    }

    internal void emitStatement(Node node)
    {
        var snippetElement = emitContext.SnippetElement(node);
        if (snippetElement != null)
        {
            emitSnippetNode(node, snippetElement.Value);
            return;
        }

        switch (node.Kind)
        {
            // Statements
            case Kind.Block:
                emitBlock(node);
                break;
            case Kind.EmptyStatement:
                emitEmptyStatement(node, false /*isEmbeddedStatement*/);
                break;
            case Kind.VariableStatement:
                emitVariableStatement(node);
                break;
            case Kind.ExpressionStatement:
                emitExpressionStatement(node);
                break;
            case Kind.IfStatement:
                emitIfStatement(node);
                break;
            case Kind.DoStatement:
                emitDoStatement(node);
                break;
            case Kind.WhileStatement:
                emitWhileStatement(node);
                break;
            case Kind.ForStatement:
                emitForStatement(node);
                break;
            case Kind.ForInStatement:
                emitForInStatement(node);
                break;
            case Kind.ForOfStatement:
                emitForOfStatement(node);
                break;
            case Kind.ContinueStatement:
                emitContinueStatement(node);
                break;
            case Kind.BreakStatement:
                emitBreakStatement(node);
                break;
            case Kind.ReturnStatement:
                emitReturnStatement(node);
                break;
            case Kind.WithStatement:
                emitWithStatement(node);
                break;
            case Kind.SwitchStatement:
                emitSwitchStatement(node);
                break;
            case Kind.LabeledStatement:
                emitLabeledStatement(node);
                break;
            case Kind.ThrowStatement:
                emitThrowStatement(node);
                break;
            case Kind.TryStatement:
                emitTryStatement(node);
                break;
            case Kind.DebuggerStatement:
                emitDebuggerStatement(node);
                break;
            case Kind.NotEmittedStatement:
                emitNotEmittedStatement(node);
                break;

            // Declaration Statements
            case Kind.FunctionDeclaration:
                emitFunctionDeclaration(node);
                break;
            case Kind.ClassDeclaration:
                emitClassDeclaration(node);
                break;
            case Kind.InterfaceDeclaration:
                emitInterfaceDeclaration(node);
                break;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                emitTypeAliasDeclaration(node);
                break;
            case Kind.EnumDeclaration:
                emitEnumDeclaration(node);
                break;
            case Kind.ModuleDeclaration:
                emitModuleDeclaration(node);
                break;
            case Kind.MissingDeclaration:
                // Missing declarations do not emit a statement.
                break;

            // Import/Export Statements
            case Kind.NamespaceExportDeclaration:
                emitNamespaceExportDeclaration(node);
                break;
            case Kind.ImportEqualsDeclaration:
                emitImportEqualsDeclaration(node);
                break;
            case Kind.ImportDeclaration:
                emitImportDeclaration(node);
                break;
            case Kind.ExportAssignment:
                emitExportAssignment(node);
                break;
            case Kind.ExportDeclaration:
                emitExportDeclaration(node);
                break;

            default:
                throw new InvalidOperationException("unhandled statement: " + node.Kind.String());
        }
    }

    //
    // Module references
    //

    internal void emitExternalModuleReference(Node node)
    {
        var state = enterNode(node);
        writeKeyword("require");
        writePunctuation("(");
        emitExpression(node.AsExternalModuleReference().Expression, OperatorPrecedence.DisallowComma);
        writePunctuation(")");
        exitNode(node, state);
    }
}
