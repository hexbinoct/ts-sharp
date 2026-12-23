// Ported from TypeScript v7.1.2: tsc/internal/ls/selectionranges.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

/// <summary>Keeps the last <c>capacity</c> ranges.</summary>
internal sealed class selectionRangeBuilder(int capacity)
{
    private readonly List<Range> ranges = [];
    private int oldestIndex;

    public void push(Range selectionRange)
    {
        if (ranges.Count < capacity)
        {
            ranges.Add(selectionRange);
            return;
        }

        ranges[oldestIndex] = selectionRange;
        oldestIndex = (oldestIndex + 1) % ranges.Count;
    }

    public SelectionRange build(SelectionRange result)
    {
        for (int i = 0; i < ranges.Count; i++)
        {
            result = new SelectionRange { Range = ranges[(oldestIndex + i) % ranges.Count], Parent = result };
        }
        return result;
    }
}

public sealed partial class LanguageService
{
    internal const int maxSelectionRangeDepth = 1000;

    public (SelectionRangeResponse, Exception) ProvideSelectionRanges(Context ctx, SelectionRangeParams @params)
    {
        var (_, sourceFile) = getProgramAndFile(@params.TextDocument.Uri);
        if (sourceFile == null)
        {
            return default;
        }

        var results = new List<SelectionRange>(@params.Positions.Length);
        foreach (var position in @params.Positions)
        {
            var positions = converters.FromLSPPositionForSourceFile(sourceFile, position, Feature.SelectionRanges);
            if (positions is not [var mapped] || !mapped.Fidelity.IsSingleSegment())
            {
                return default;
            }
            if (new smartSelection(converters, mapped.Script, mapped.Position).getSmartSelectionRange() is { } selectionRange)
            {
                results.Add(selectionRange);
            }
        }

        return (results.ToArray(), null);
    }
}

public static partial class LanguageServiceUtil
{
    internal static Node[] getSelectionChildren(NodeFactory factory, Node node, SourceFile sourceFile)
    {
        var children = getChildrenFromNonJSDocNode(node, sourceFile).ToArray();
        if (!IsMappedTypeNode(node) || children.Length < 2)
        {
            return children;
        }

        var openBraceToken = children[0];
        var closeBraceToken = children[^1];
        if (openBraceToken.Kind != Kind.OpenBraceToken || closeBraceToken.Kind != Kind.CloseBraceToken)
        {
            return children;
        }

        var mappedType = node.AsMappedTypeNode();

        // Group `-/+readonly` and `-/+?`.
        var groupedWithPlusMinusTokens = groupChildren(factory, children.AsSpan(1..^1), child =>
            child == mappedType.ReadonlyToken || child.Kind == Kind.ReadonlyKeyword || child == mappedType.QuestionToken || child.Kind == Kind.QuestionToken);

        // Group the type parameter with its surrounding brackets.
        var groupedWithBrackets = groupChildren(factory, groupedWithPlusMinusTokens, static child =>
            child.Kind is Kind.OpenBracketToken or Kind.TypeParameter or Kind.CloseBracketToken);

        // Go exposes the trailing semicolon directly, so keep it in the right-hand
        // group to produce the same effective selection tree as Strada.
        return [openBraceToken, createSyntaxList(factory, splitChildrenAtColon(factory, groupedWithBrackets)), closeBraceToken];
    }

    private static Node[] groupChildren(NodeFactory factory, ReadOnlySpan<Node> children, Func<Node, bool> groupOn)
    {
        var result = new List<Node>();
        int groupStart = 0;
        for (int i = 0; i < children.Length; i++)
        {
            if (groupOn(children[i]))
            {
                continue;
            }
            if (i > groupStart)
            {
                result.Add(createSyntaxList(factory, children[groupStart..i].ToArray()));
            }
            result.Add(children[i]);
            groupStart = i + 1;
        }
        if (children.Length > groupStart)
        {
            result.Add(createSyntaxList(factory, children[groupStart..].ToArray()));
        }
        return result.ToArray();
    }

    /// <summary>Go: <c>splitChildren</c>, whose other parameters have one value only.</summary>
    private static Node[] splitChildrenAtColon(NodeFactory factory, Node[] children)
    {
        int splitTokenIndex = Array.FindIndex(children, static child => child.Kind == Kind.ColonToken);
        if (children.Length < 2 || splitTokenIndex == -1)
        {
            return children;
        }

        var result = new List<Node>(3);
        if (splitTokenIndex > 0)
        {
            result.Add(createSyntaxList(factory, children[..splitTokenIndex]));
        }
        result.Add(children[splitTokenIndex]);
        if (splitTokenIndex + 1 < children.Length)
        {
            result.Add(createSyntaxList(factory, children[(splitTokenIndex + 1)..]));
        }
        return result.ToArray();
    }

    private static Node createSyntaxList(NodeFactory factory, Node[] children)
    {
        var list = factory.NewSyntaxList(children);
        list.Loc = new TextRange(children[0].Pos(), children[^1].End());
        return list;
    }
}

/// <summary>Go: the locals and closures of <c>getSmartSelectionRange</c>.</summary>
internal sealed class smartSelection(LsConv.Converters converters, SourceFile sourceFile, int pos)
{
    private readonly NodeFactory factory = new();

    // Traversal discovers ranges from broadest to most specific, so retain the newest ranges nearest to the cursor
    private readonly selectionRangeBuilder ranges = new(LanguageService.maxSelectionRangeDepth - 1);
    private Range lastRange;

    /// <summary>The node whose children are visited, and the child to go on with.</summary>
    private Node parent, next;

    public SelectionRange getSmartSelectionRange()
    {
        SelectionRange root = null;
        if (sourceFile.ContentMapper() == "")
        {
            var (fullRange, _) = converters.ToLSPRange(sourceFile, new TextRange(sourceFile.Pos(), sourceFile.End()));
            root = new SelectionRange { Range = fullRange };
            lastRange = fullRange;
        }

        var visitor = NodeVisitor.NewNodeVisitor(visit, factory, new NodeVisitorHooks { VisitNodes = visitNodes });
        for (Node current = sourceFile; current != null; current = next)
        {
            next = null;
            parent = current;

            // Visit JSDoc nodes first if they exist
            foreach (var jsdoc in current.JSDoc(sourceFile) ?? [])
            {
                visit(jsdoc);
            }

            current.VisitEachChild(visitor);
        }
        return ranges.build(root);
    }

    private bool nodeContainsPosition(Node node) =>
        ScannerUtil.GetTokenPosOfNode(node, sourceFile, true /*includeJSDoc*/) <= pos && pos < node.End();

    private bool positionShouldSnapToNode(Node node) =>
        pos < node.End()
        || node.End() == pos && AstNavUtil.GetTouchingPropertyName(sourceFile, pos) is { } touchingPropertyName && touchingPropertyName.Pos() < node.End();

    private void pushSelectionRange(int start, int end)
    {
        if (start == end || !(start <= pos && pos <= end))
        {
            return;
        }

        var (lspRange, fidelity) = converters.ToLSPRangeForFeature(sourceFile, new TextRange(start, end), Feature.SelectionRanges);
        if (fidelity.IsNone() || lastRange == lspRange)
        {
            return;
        }
        lastRange = lspRange;

        ranges.push(lspRange);
    }

    private void pushSelectionCommentRange(int start, int end)
    {
        pushSelectionRange(start, end);

        int commentPos = start;
        string text = sourceFile.Text();
        while (commentPos < end && commentPos < text.Length && text[commentPos] == '/')
        {
            commentPos++;
        }
        pushSelectionRange(commentPos, end);
    }

    private bool positionsAreOnSameLine(int pos1, int pos2) =>
        pos1 == pos2 || getLineOfPosition(sourceFile, pos1) == getLineOfPosition(sourceFile, pos2);

    private bool shouldSkipNode(Node node) =>
        IsBlock(node)
        || IsTemplateSpan(node) || IsTemplateHead(node) || IsTemplateTail(node)
        || IsVariableDeclarationList(node) && IsVariableStatement(parent)
        // Skip lone variable declarations
        || IsVariableDeclaration(node) && IsVariableDeclarationList(parent) && parent.AsVariableDeclarationList().Declarations.Nodes.Length == 1
        || IsJSDocTypeExpression(node) || IsJSDocSignature(node) || IsJSDocTypeLiteral(node);

    private int startOf(Node node) => AstNavUtil.GetStartOfNode(node, sourceFile, false);

    private Node visit(Node node)
    {
        if (node == null || next != null)
        {
            return node;
        }
        foreach (var comment in ScannerUtil.GetTrailingCommentRanges(factory, sourceFile.Text(), node.End()))
        {
            if (comment.Kind == Kind.SingleLineCommentTrivia)
            {
                pushSelectionCommentRange(comment.Pos(), comment.End());
            }
            break;
        }

        if (!nodeContainsPosition(node))
        {
            return node;
        }

        // Add range for multi-line function bodies before skipping the block
        if (IsBlock(node) && IsFunctionLikeDeclaration(parent) && !positionsAreOnSameLine(startOf(node), node.End()))
        {
            pushSelectionRange(startOf(node), node.End());
        }

        // Synthesize a stop for '${ ... }' since '${' and '}' actually belong to siblings.
        if (IsTemplateSpan(parent) && parent.AsTemplateSpan().Literal is { } literal)
        {
            // Start from just before the '${' and end after the '}'
            // The '${' is 2 characters before the expression start
            int spanStart = node.Pos() - 2;
            // The '}' is the first character of the template literal (middle or tail)
            int spanEnd = startOf(literal) + 1;
            // Validate the positions are reasonable
            if (spanStart >= 0 && spanEnd <= sourceFile.Text().Length && spanStart < spanEnd)
            {
                pushSelectionRange(spanStart, spanEnd);
            }
        }

        if (!shouldSkipNode(node))
        {
            int start = startOf(node);
            int end = node.End();
            pushSelectionRange(start, end);

            if (IsMappedTypeNode(node))
            {
                for (var selectionParent = node; selectionParent != null;)
                {
                    var selectionChild = pushSelectionChild(selectionParent);
                    selectionParent = selectionChild != null && IsSyntaxList(selectionChild) ? selectionChild : null;
                }
            }

            // String literals should have a stop both inside and outside their quotes.
            if (IsStringLiteral(node) || node.Kind is Kind.TemplateExpression or Kind.NoSubstitutionTemplateLiteral)
            {
                // Only add inner content range if there's actually content (handles unterminated literals)
                if (start + 1 < end - 1)
                {
                    pushSelectionRange(start + 1, end - 1);
                }
            }
        }

        next = node;
        return node;
    }

    private Node pushSelectionChild(Node selectionParent)
    {
        foreach (var child in getSelectionChildren(factory, selectionParent, sourceFile))
        {
            int childStart = ScannerUtil.GetTokenPosOfNode(child, sourceFile, true /*includeJSDoc*/);
            if (childStart > pos)
            {
                break;
            }
            if (positionShouldSnapToNode(child))
            {
                pushSelectionRange(childStart, child.End());
                return child;
            }
        }
        return null;
    }

    private NodeList visitNodes(NodeList nodes, NodeVisitor v)
    {
        if (nodes is { Nodes.Length: > 0 } && !IsVariableDeclarationList(parent) && !IsTemplateExpression(parent))
        {
            int start = startOf(nodes.Nodes[0]);
            int end = nodes.Nodes[^1].End();

            if (start <= pos && pos < end)
            {
                pushSelectionRange(start, end);
            }
        }
        return v.VisitNodes(nodes);
    }
}
