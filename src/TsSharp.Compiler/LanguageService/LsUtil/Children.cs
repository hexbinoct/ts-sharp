// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/children.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Scanning;

namespace TsSharp.LanguageServices.LsUtil;

public static partial class LsUtilities
{
    /// <summary>Replaces last(node.getChildren(sourceFile))</summary>
    public static Node GetLastChild(Node node, SourceFile sourceFile)
    {
        var lastChildNode = GetLastVisitedChild(node, sourceFile);
        if (AstUtil.IsJSDocSingleCommentNode(node) && lastChildNode == null)
        {
            return null;
        }
        var tokenStartPos = lastChildNode != null ? lastChildNode.End() : node.Pos();
        Node lastToken = null;
        var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, tokenStartPos);
        for (var startPos = tokenStartPos; startPos < node.End();)
        {
            var tokenKind = scanner.Token();
            var tokenFullStart = scanner.TokenFullStart();
            var tokenEnd = scanner.TokenEnd();
            lastToken = sourceFile.GetOrCreateToken(tokenKind, tokenFullStart, tokenEnd, node, scanner.TokenFlags());
            startPos = tokenEnd;
            scanner.Scan();
        }
        return lastToken ?? lastChildNode;
    }

    public static Node GetLastToken(Node node, SourceFile sourceFile)
    {
        // Go recurses into the last child; a loop is the same walk.
        while (true)
        {
            if (node == null)
            {
                return null;
            }

            if (AstUtil.IsTokenKind(node.Kind) || AstUtil.IsIdentifier(node))
            {
                return null;
            }

            AssertHasRealPosition(node);

            var lastChild = GetLastChild(node, sourceFile);
            if (lastChild == null)
            {
                return null;
            }

            if (lastChild.Kind < Kind.FirstNode)
            {
                return lastChild;
            }
            node = lastChild;
        }
    }

    /// <summary>
    /// Gets the last visited child of the given node.
    /// NOTE: This doesn't include unvisited tokens; for this, use <see cref="GetLastChild"/> or <see cref="GetLastToken"/>.
    /// </summary>
    public static Node GetLastVisitedChild(Node node, SourceFile sourceFile)
    {
        // Go: astnav.VisitEachChildAndJSDoc with a visitNode and a visitNodeList hook that both overwrite lastChild;
        // the list hook scans a list from its end. Plain child enumeration in the same order ends on the same node.
        var finder = new lastVisitedChildFinder();
        foreach (var jsdoc in (ReadOnlySpan<Node>)node.JSDoc(sourceFile))
        {
            finder.Visit(jsdoc);
        }
        node.ForEachChild(ref finder);
        return finder.lastChild;
    }

    private struct lastVisitedChildFinder : INodeVisitor
    {
        internal Node lastChild;

        public bool Visit(Node n)
        {
            // astnav's visitor hides the comment of a JSDoc node that has a single comment.
            if ((n.Flags & NodeFlags.Reparsed) == 0 && !AstUtil.IsJSDocSingleCommentNodeComment(n))
            {
                lastChild = n;
            }
            return false;
        }
    }

    public static Node GetFirstToken(Node node, SourceFile sourceFile)
    {
        // Go recurses into the first child; a loop is the same walk.
        while (true)
        {
            if (AstUtil.IsIdentifier(node) || AstUtil.IsTokenKind(node.Kind))
            {
                return null;
            }
            AssertHasRealPosition(node);
            // Go's closure tests the flags of the node, not those of the child: a reparsed node has no first child.
            var finder = new firstChildFinder();
            if ((node.Flags & NodeFlags.Reparsed) == 0)
            {
                node.ForEachChild(ref finder);
            }
            var firstChild = finder.firstChild;

            var tokenEndPosition = firstChild != null ? firstChild.Pos() : node.End();
            if (node.Pos() < tokenEndPosition)
            {
                var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, node.Pos());
                return sourceFile.GetOrCreateToken(scanner.Token(), scanner.TokenFullStart(), scanner.TokenEnd(), node, scanner.TokenFlags());
            }

            if (firstChild == null)
            {
                return null;
            }
            if (firstChild.Kind < Kind.FirstNode)
            {
                return firstChild;
            }
            node = firstChild;
        }
    }

    private struct firstChildFinder : INodeVisitor
    {
        internal Node firstChild;

        public bool Visit(Node n)
        {
            firstChild = n;
            return true;
        }
    }

    public static void AssertHasRealPosition(Node node)
    {
        if (AstUtil.PositionIsSynthesized(node.Pos()) || AstUtil.PositionIsSynthesized(node.End()))
        {
            throw new InvalidOperationException("Node must have a real position for this operation.");
        }
    }
}
