// Ported from TypeScript v7.1.2: tsc/internal/ls/change/delete.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.Formatting.FormatUtil;

namespace TsSharp.LanguageServices.Change;

public sealed partial class Tracker
{
    /// <summary>
    /// deleteDeclaration deletes a node with smart handling for different node types.
    /// This handles special cases like import specifiers in lists, parameters, etc.
    /// </summary>
    private void deleteDeclaration(HashSet<Node> deletedNodesInLists, SourceFile sourceFile, Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
                var oldFunction = node.Parent;
                if (oldFunction.Kind == Kind.ArrowFunction &&
                    oldFunction.AsArrowFunction().Parameters.Nodes.Length == 1 &&
                    FindChildOfKind(oldFunction, Kind.OpenParenToken, sourceFile) == null)
                {
                    // Lambdas with exactly one parameter are special because, after removal, there
                    // must be an empty parameter list (i.e. `()`) and this won't necessarily be the
                    // case if the parameter is simply removed (e.g. in `x => 1`).
                    ReplaceTextRangeWithText(sourceFile, GetAdjustedRange(sourceFile, node, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include), "()");
                }
                else
                {
                    deleteNodeInList(deletedNodesInLists, sourceFile, node);
                }
                break;

            case Kind.ImportDeclaration:
            case Kind.ImportEqualsDeclaration:
                bool isFirstImport = sourceFile.Imports() is [var firstImport, ..] && node == firstImport.Parent ||
                    node == CoreUtil.Find(sourceFile.Statements.Nodes, IsAnyImportSyntax);
                // For first import, leave header comment in place, otherwise only delete JSDoc comments
                DeleteNode(
                    sourceFile,
                    node,
                    isFirstImport ? LeadingTriviaOption.Exclude : hasJSDocNodes(node) ? LeadingTriviaOption.JSDoc : LeadingTriviaOption.StartLine,
                    TrailingTriviaOption.Include);
                break;

            case Kind.BindingElement:
                var pattern = node.Parent;
                bool preserveComma = pattern.Kind == Kind.ArrayBindingPattern &&
                    node != pattern.AsBindingPattern().Elements.Nodes[^1];
                if (preserveComma)
                {
                    DeleteNode(sourceFile, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Exclude);
                }
                else
                {
                    deleteNodeInList(deletedNodesInLists, sourceFile, node);
                }
                break;

            case Kind.VariableDeclaration:
                deleteVariableDeclaration(deletedNodesInLists, sourceFile, node);
                break;

            case Kind.TypeParameter:
                deleteNodeInList(deletedNodesInLists, sourceFile, node);
                break;

            case Kind.ImportSpecifier:
                var namedImports = node.Parent;
                if (namedImports.AsNamedImports().Elements.Nodes.Length == 1)
                {
                    deleteImportBinding(sourceFile, namedImports);
                }
                else
                {
                    deleteNodeInList(deletedNodesInLists, sourceFile, node);
                }
                break;

            case Kind.NamespaceImport:
                deleteImportBinding(sourceFile, node);
                break;

            case Kind.SemicolonToken:
                DeleteNode(sourceFile, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Exclude);
                break;

            case Kind.TypeKeyword:
            // For type keyword in import clauses, we need to delete the keyword and any trailing space
            // The trailing space is part of the next token's leading trivia, so we include it
            case Kind.FunctionKeyword:
                DeleteNode(sourceFile, node, LeadingTriviaOption.Exclude, TrailingTriviaOption.Include);
                break;

            case Kind.ClassDeclaration:
            case Kind.FunctionDeclaration:
                DeleteNode(sourceFile, node, hasJSDocNodes(node) ? LeadingTriviaOption.JSDoc : LeadingTriviaOption.StartLine, TrailingTriviaOption.Include);
                break;

            default:
                if (node.Parent == null)
                {
                    // a misbehaving client can reach here with the SourceFile node
                    DeleteNode(sourceFile, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
                }
                else if (node.Parent.Kind == Kind.ImportClause && node.Parent.AsImportClause().Name() == node)
                {
                    deleteDefaultImport(sourceFile, node.Parent);
                }
                else if (node.Parent.Kind == Kind.CallExpression && Array.IndexOf(node.Parent.AsCallExpression().Arguments.Nodes, node) >= 0)
                {
                    deleteNodeInList(deletedNodesInLists, sourceFile, node);
                }
                else
                {
                    DeleteNode(sourceFile, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
                }
                break;
        }
    }

    private void deleteDefaultImport(SourceFile sourceFile, Node importClause)
    {
        var clause = importClause.AsImportClause();
        if (clause.NamedBindings == null)
        {
            // Delete the whole import
            DeleteNode(sourceFile, importClause.Parent, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
            return;
        }
        // import |d,| * as ns from './file'
        var name = clause.Name();
        int start = GetStartOfNode(name, sourceFile, false);
        var nextToken = GetTokenAtPosition(sourceFile, name.End());
        if (nextToken != null && nextToken.Kind == Kind.CommaToken)
        {
            // shift first non-whitespace position after comma to the start position of the node
            int end = ScannerUtil.SkipTriviaEx(sourceFile.Text(), nextToken.End(), s_stopAtComments);
            ReplaceTextRangeWithText(sourceFile, new TextRange(start, end), "");
        }
        else
        {
            DeleteNode(sourceFile, name, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
        }
    }

    private void deleteImportBinding(SourceFile sourceFile, Node node)
    {
        var importClause = node.Parent.AsImportClause();
        if (importClause.Name() != null)
        {
            // Delete named imports while preserving the default import
            // import d|, * as ns| from './file'
            // import d|, { a }| from './file'
            var previousToken = GetTokenAtPosition(sourceFile, node.Pos() - 1);
            Debug.Assert(previousToken != null, "previousToken should not be nil");
            int start = GetStartOfNode(previousToken, sourceFile, false);
            ReplaceTextRangeWithText(sourceFile, new TextRange(start, node.End()), "");
        }
        else
        {
            // Delete the entire import declaration
            // |import * as ns from './file'|
            // |import { a } from './file'|
            var importDecl = FindAncestorKind(node, Kind.ImportDeclaration);
            Debug.Assert(importDecl != null, "importDecl should not be nil");
            DeleteNode(sourceFile, importDecl, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
        }
    }

    private void deleteVariableDeclaration(HashSet<Node> deletedNodesInLists, SourceFile sourceFile, Node node)
    {
        var parent = node.Parent;

        if (parent.Kind == Kind.CatchClause)
        {
            // TODO: There's currently no unused diagnostic for this, could be a suggestion
            var openParen = FindChildOfKind(parent, Kind.OpenParenToken, sourceFile);
            var closeParen = FindChildOfKind(parent, Kind.CloseParenToken, sourceFile);
            Debug.Assert(openParen != null && closeParen != null, "catch clause should have parens");
            DeleteNodeRange(sourceFile, openParen, closeParen, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
            return;
        }

        if (parent.AsVariableDeclarationList().Declarations.Nodes.Length != 1)
        {
            deleteNodeInList(deletedNodesInLists, sourceFile, node);
            return;
        }

        var gp = parent.Parent;
        switch (gp.Kind)
        {
            case Kind.ForOfStatement:
            case Kind.ForInStatement:
                ReplaceNode(sourceFile, node, NodeFactory.NewObjectLiteralExpression(NodeFactory.NewNodeList([]), false));
                break;

            case Kind.ForStatement:
                DeleteNode(sourceFile, parent, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
                break;

            case Kind.VariableStatement:
                DeleteNode(sourceFile, gp, hasJSDocNodes(gp) ? LeadingTriviaOption.JSDoc : LeadingTriviaOption.StartLine, TrailingTriviaOption.Include);
                break;

            default:
                Debug.Fail("Unexpected grandparent kind: " + gp.Kind);
                break;
        }
    }

    private void deleteNodeInList(HashSet<Node> deletedNodesInLists, SourceFile sourceFile, Node node)
    {
        var containingList = GetContainingList(node, sourceFile);
        Debug.Assert(containingList != null, "containingList should not be nil");
        int index = Array.IndexOf(containingList.Nodes, node);
        Debug.Assert(index != -1, "node should be in containing list");

        if (containingList.Nodes.Length == 1)
        {
            DeleteNode(sourceFile, node, LeadingTriviaOption.IncludeAll, TrailingTriviaOption.Include);
            return;
        }

        // Note: We will only delete a comma *after* a node. This will leave a trailing comma if we delete the last node.
        // That's handled in the end by finishTrailingCommaAfterDeletingNodesInList.
        bool added = deletedNodesInLists.Add(node);
        Debug.Assert(added, "Deleting a node twice");

        int startPos = startPositionToDeleteNodeInList(sourceFile, node);
        int endPos = index == containingList.Nodes.Length - 1
            ? getAdjustedEndPosition(sourceFile, node, TrailingTriviaOption.None)
            : endPositionToDeleteNodeInList(sourceFile, node, index > 0 ? containingList.Nodes[index - 1] : null, containingList.Nodes[index + 1]);

        ReplaceTextRangeWithText(sourceFile, new TextRange(startPos, endPos), "");
    }

    /// <summary>startPositionToDeleteNodeInList finds the first non-whitespace position in the leading trivia of the node</summary>
    private int startPositionToDeleteNodeInList(SourceFile sourceFile, Node node)
    {
        int start = getAdjustedStartPosition(sourceFile, node, LeadingTriviaOption.IncludeAll, false);
        return ScannerUtil.SkipTriviaEx(sourceFile.Text(), start, s_stopAtComments);
    }

    private int endPositionToDeleteNodeInList(SourceFile sourceFile, Node node, Node prevNode, Node nextNode)
    {
        int end = startPositionToDeleteNodeInList(sourceFile, nextNode);
        if (prevNode == null || positionsAreOnSameLine(getAdjustedEndPosition(sourceFile, node, TrailingTriviaOption.Include), end, sourceFile))
        {
            return end;
        }
        var token = FindPrecedingToken(sourceFile, GetStartOfNode(nextNode, sourceFile, false));
        if (isSeparator(node, token))
        {
            var prevToken = FindPrecedingToken(sourceFile, GetStartOfNode(node, sourceFile, false));
            if (isSeparator(prevNode, prevToken))
            {
                string text = sourceFile.Text();
                int pos = ScannerUtil.SkipTriviaEx(text, token.End(), s_stopAfterLineBreakOrAtComments);
                if (positionsAreOnSameLine(GetStartOfNode(prevToken, sourceFile, false), GetStartOfNode(token, sourceFile, false), sourceFile))
                {
                    return pos > 0 && isLineBreakAt(text, pos - 1) ? pos - 1 : pos;
                }
                if (isLineBreakAt(text, pos))
                {
                    return pos;
                }
            }
        }
        return end;
    }

    private static bool positionsAreOnSameLine(int pos1, int pos2, SourceFile sourceFile) =>
        GetLineStartPositionForPosition(pos1, sourceFile) == GetLineStartPositionForPosition(pos2, sourceFile);

    /// <summary>hasJSDocNodes checks if a node has JSDoc comments</summary>
    private static bool hasJSDocNodes(Node node) => node?.JSDoc(null) is { Length: > 0 };
}
