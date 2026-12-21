// Ported from TypeScript v7.1.2: tsc/internal/astnav/tokens.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanner;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.AstNav;

// The namespace TsSharp.Scanner shadows the type of the same name inside TsSharp.*; alias the type once, inside the
// namespace declaration so the alias is found before the sibling namespace.
using Scanner = TsSharp.Scanner.Scanner;

/// <summary>
/// Package-level functions of Go package <c>astnav</c>.
/// <para>
/// Go's implementation is built from closures that capture mutable locals (and, for the recursive finders, a fresh set
/// of closures per recursion level). Each finder here is a small private state class whose instance methods are the
/// closures; the per-level state is reset at the start of each level, which is equivalent because Go never reads a
/// level's state after recursing (every recursive call is a tail call).
/// </para>
/// </summary>
public static partial class AstNavUtil
{
    internal static bool shouldRescanLessThanLessThanToken(Scanner s, Node containingNode, Kind token) =>
        token == Kind.LessThanLessThanToken && IsJsxChild(containingNode);

    internal static Kind scanNavigationToken(Scanner s, Node containingNode)
    {
        var token = s.Token();
        if (shouldRescanLessThanLessThanToken(s, containingNode, token))
        {
            return s.ReScanJsxToken(true /*allowMultilineJsxText*/);
        }
        return token;
    }

    private static readonly Func<Node, bool> isTouchingPropertyNameCandidate = static node =>
        IsPropertyNameLiteral(node) || IsKeywordKind(node.Kind) || IsPrivateIdentifier(node);

    public static Node GetTouchingPropertyName(SourceFile sourceFile, int position) =>
        getTokenAtPosition(sourceFile, position, false /*allowPositionInLeadingTrivia*/, isTouchingPropertyNameCandidate);

    public static List<Node> GetPossibleSymbolReferenceNodes(SourceFile sourceFile, string symbolName, Node container) =>
        CoreUtil.MapNonNil<int, Node>(CollectionsMarshal.AsSpan(GetPossibleSymbolReferencePositions(sourceFile, symbolName, container)), pos =>
        {
            var referenceLocation = GetTouchingPropertyName(sourceFile, pos);
            if (referenceLocation != sourceFile.AsNode())
            {
                return referenceLocation;
            }
            return null;
        });

    public static List<int> GetPossibleSymbolReferencePositions(SourceFile sourceFile, string symbolName, Node container)
    {
        var positions = new List<int>();

        // TODO: Cache symbol existence for files to save text search
        // Also, need to make this work for unicode escapes.

        // Be resilient in the face of a symbol with no name or zero length name
        if (symbolName == "")
        {
            return positions;
        }

        // UTF16: Go measures text and symbolName in UTF-8 bytes; all positions here are UTF-16 offsets, consistently.
        ReadOnlySpan<char> text = sourceFile.Text();
        var sourceLength = text.Length;
        var symbolNameLength = symbolName.Length;

        if (container == null)
        {
            container = sourceFile.AsNode();
        }

        var foundIndex = text[container.Pos()..].IndexOf(symbolName, StringComparison.Ordinal);
        if (foundIndex == -1)
        {
            return positions;
        }
        var position = container.Pos() + foundIndex;
        var endPos = container.End();
        while (position >= 0 && position < endPos)
        {
            // We found a match. Make sure the runes before and after it are not identifier parts.
            var endPosition = position + symbolNameLength;
            var before = CharUtil.CodePointBefore(text, position, out _);
            var after = CharUtil.CodePointAt(text, endPosition, out _);

            if ((position == 0 || !ScannerUtil.IsIdentifierPart(before)) &&
                (endPosition == sourceLength || !ScannerUtil.IsIdentifierPart(after)))
            {
                // Found a real match.  Keep searching.
                positions.Add(position);
            }
            var startIndex = position + symbolNameLength + 1;
            if (startIndex > text.Length)
            {
                break;
            }
            var nextIndex = text[startIndex..].IndexOf(symbolName, StringComparison.Ordinal);
            if (nextIndex != -1)
            {
                position = startIndex + nextIndex;
            }
            else
            {
                break;
            }
        }

        return positions;
    }

    public static Node GetTouchingToken(SourceFile sourceFile, int position) =>
        getTokenAtPosition(sourceFile, position, false /*allowPositionInLeadingTrivia*/, null);

    public static Node GetTokenAtPosition(SourceFile sourceFile, int position) =>
        getTokenAtPosition(sourceFile, position, true /*allowPositionInLeadingTrivia*/, null);

    /// <summary>The closures and captured locals of Go's getTokenAtPosition.</summary>
    private sealed class tokenAtPositionState
    {
        internal SourceFile sourceFile;
        internal int position;
        internal bool allowPositionInLeadingTrivia;
        internal Func<Node, bool> includePrecedingTokenAtEndPosition;

        // `next` tracks the node whose children will be visited on the next iteration.
        // `prevSubtree` is a node whose end position is equal to the target position,
        // only if `includePrecedingTokenAtEndPosition` is provided. Once set, the next
        // iteration of the loop will test the rightmost token of `prevSubtree` to see
        // if it should be returned.
        internal Node next;
        internal Node prevSubtree;
        // `left` tracks the lower boundary of the node/token that could be returned,
        // and is eventually the scanner's start position, if the scanner is used.
        internal int left;
        // `nodeAfterLeft` tracks the first node we visit after visiting the node that advances `left`.
        // When scanning in between nodes for token, we should only scan up to the start of `nodeAfterLeft`.
        internal Node nodeAfterLeft;

        internal Node getIncludedPrecedingToken(Node subtree)
        {
            var child = FindPrecedingTokenEx(sourceFile, position, subtree, false /*excludeJSDoc*/);
            if (child != null && child.End() == position && includePrecedingTokenAtEndPosition(child))
            {
                return child;
            }
            return null;
        }

        internal int testNode(Node node)
        {
            if (node.Kind != Kind.EndOfFile && node.End() == position &&
                includePrecedingTokenAtEndPosition != null && (node.Flags & NodeFlags.Reparsed) == 0)
            {
                if (prevSubtree != null && getIncludedPrecedingToken(prevSubtree) != null)
                {
                    return 0;
                }
                prevSubtree = node;
            }

            // A node "contains" the position if position < end, except nodes at the file end
            // treat end as inclusive (there's nowhere else to look). This applies to the EOF
            // token itself, and to JSDoc nodes reaching EOF (e.g. unterminated JSDoc comments).
            if (node.End() < position || node.End() == position &&
                node.Kind != Kind.EndOfFile &&
                (!IsJSDocKind(node.Kind) || node.End() != sourceFile.EndOfFileToken.End()))
            {
                return -1;
            }
            var nodePos = getPosition(node, sourceFile, allowPositionInLeadingTrivia);
            if (nodePos > position)
            {
                return 1;
            }
            return 0;
        }

        // We zero in on the node that contains the target position by visiting each
        // child and JSDoc comment of the current node. Node children are walked in
        // order, while node lists are binary searched.
        internal Node visitNode(Node node, NodeVisitor _)
        {
            // We can't abort visiting children, so once a match is found, we set `next`
            // and do nothing on subsequent visits.
            if (node == null || (node.Flags & NodeFlags.Reparsed) != 0)
            {
                return node;
            }
            if (nodeAfterLeft == null)
            {
                nodeAfterLeft = node;
            }
            if (next == null)
            {
                var result = testNode(node);
                switch (result)
                {
                    case -1:
                        if (!IsJSDocKind(node.Kind))
                        {
                            // We can't move the left boundary into or beyond JSDoc,
                            // because we may end up returning the token after this JSDoc,
                            // constructing it with the scanner, and we need to include
                            // all its leading trivia in its position.
                            left = node.End();
                        }
                        nodeAfterLeft = null;
                        break;
                    case 0:
                        next = node;
                        break;
                }
            }
            return node;
        }

        internal NodeList visitNodeList(NodeList nodeList, NodeVisitor _)
        {
            if (nodeList == null || nodeList.Nodes.Length == 0)
            {
                return nodeList;
            }
            if (nodeAfterLeft == null)
            {
                foreach (var node in nodeList.Nodes)
                {
                    if ((node.Flags & NodeFlags.Reparsed) == 0)
                    {
                        nodeAfterLeft = node;
                        break;
                    }
                }
            }
            if (next == null)
            {
                if (nodeList.End() == position && includePrecedingTokenAtEndPosition != null)
                {
                    left = nodeList.End();
                    nodeAfterLeft = null;
                    var nodesBackward = nodeList.Nodes;
                    for (var i = nodesBackward.Length - 1; i >= 0; i--)
                    {
                        var v = nodesBackward[i];
                        if ((v.Flags & NodeFlags.Reparsed) == 0)
                        {
                            prevSubtree = v;
                            break;
                        }
                    }
                }
                else if (nodeList.End() <= position)
                {
                    left = nodeList.End();
                    nodeAfterLeft = null;
                }
                else if (nodeList.Pos() <= position)
                {
                    var nodes = nodeList.Nodes;
                    var (index, match) = CoreUtil.BinarySearchUniqueFunc<Node>(nodes, (middle, node) =>
                    {
                        if ((node.Flags & NodeFlags.Reparsed) != 0)
                        {
                            return 0;
                        }
                        var cmp = testNode(node);
                        if (cmp < 0)
                        {
                            left = node.End();
                            nodeAfterLeft = null;
                            for (var i = middle + 1; i < nodes.Length; i++)
                            {
                                if ((nodes[i].Flags & NodeFlags.Reparsed) == 0)
                                {
                                    nodeAfterLeft = nodes[i];
                                    break;
                                }
                            }
                        }
                        return cmp;
                    });
                    if (match && (nodes[index].Flags & NodeFlags.Reparsed) != 0)
                    {
                        // filter and search again
                        nodes = CoreUtil.Filter(nodes, static node => (node.Flags & NodeFlags.Reparsed) == 0);
                        (index, match) = CoreUtil.BinarySearchUniqueFunc<Node>(nodes, (middle, node) =>
                        {
                            var cmp = testNode(node);
                            if (cmp < 0)
                            {
                                left = node.End();
                                if (middle + 1 < nodes.Length)
                                {
                                    nodeAfterLeft = nodes[middle + 1];
                                }
                                else
                                {
                                    nodeAfterLeft = null;
                                }
                            }
                            return cmp;
                        });
                    }
                    if (match)
                    {
                        next = nodes[index];
                    }
                }
            }
            return nodeList;
        }
    }

    internal static Node getTokenAtPosition(
        SourceFile sourceFile,
        int position,
        bool allowPositionInLeadingTrivia,
        Func<Node, bool> includePrecedingTokenAtEndPosition)
    {
        // getTokenAtPosition returns a token at the given position in the source file.
        // The token can be a real node in the AST, or a synthesized token constructed
        // with information from the scanner. Synthesized tokens are only created when
        // needed, and they are stored in the source file's token cache such that multiple
        // calls to getTokenAtPosition with the same position will return the same object
        // in memory. If there is no token at the given position (possible when
        // `allowPositionInLeadingTrivia` is false), the lowest node that encloses the
        // position is returned.
        var s = new tokenAtPositionState
        {
            sourceFile = sourceFile,
            position = position,
            allowPositionInLeadingTrivia = allowPositionInLeadingTrivia,
            includePrecedingTokenAtEndPosition = includePrecedingTokenAtEndPosition,
            left = 0,
        };
        var current = sourceFile.AsNode();

        var visitor = getNodeVisitor(s.visitNode, s.visitNodeList);
        while (true)
        {
            visitEachChildAndJSDoc(current, sourceFile, visitor);
            // If prevSubtree was set on the last iteration, it ends at the target position.
            // Check if the rightmost token of prevSubtree should be returned based on the
            // `includePrecedingTokenAtEndPosition` callback.
            if (s.prevSubtree != null)
            {
                var child = s.getIncludedPrecedingToken(s.prevSubtree);
                if (child != null)
                {
                    // Optimization: includePrecedingTokenAtEndPosition only ever returns true
                    // for real AST nodes, so we don't run the scanner here.
                    return child;
                }
                s.prevSubtree = null;
            }

            // No node was found that contains the target position, so we've gone as deep as
            // we can in the AST. We've either found a token, or we need to run the scanner
            // to construct one that isn't stored in the AST.
            if (s.next == null)
            {
                if (IsTokenKind(current.Kind) || shouldSkipChild(current))
                {
                    return current;
                }
                var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, s.left);
                var end = current.End();
                // We should only scan up to the start of the next node in the AST after the node ending at position `left`.
                // It is necessary to enforce this invariant in cases where `position` occurs in between two node/tokens,
                // such that we would not find a token in the loop below before we reach the next node.
                // We can fall into this case when `allowPositionInLeadingTrivia` is false and `position` is in a leading trivia,
                // or when `position` would be in the leading trivia of a node but this node is inside JSDoc:
                // ```
                // /**
                //  * @type {{
                //  */*$*/ identifier: boolean;
                //  * }}
                //  */
                // ```
                // The position of marker '$' falls in between the asterisk token and the identifier token, but is not
                // part of the leading trivia for `identifier`.
                if (s.nodeAfterLeft != null)
                {
                    end = s.nodeAfterLeft.Pos();
                }
                while (s.left < end)
                {
                    var token = scanNavigationToken(scanner, current);
                    var tokenFullStart = scanner.TokenFullStart();
                    var tokenStart = allowPositionInLeadingTrivia ? tokenFullStart : scanner.TokenStart();
                    var tokenEnd = scanner.TokenEnd();
                    var flags = scanner.TokenFlags();
                    if (tokenEnd > end)
                    {
                        break;
                    }
                    if (tokenStart <= position && (position < tokenEnd))
                    {
                        if (token == Kind.Identifier || !IsTokenKind(token))
                        {
                            if (IsJSDocKind(current.Kind))
                            {
                                return current;
                            }
                            throw new InvalidOperationException($"did not expect {current.Kind.String()} to have {token.String()} in its trivia");
                        }
                        return sourceFile.GetOrCreateToken(token, tokenFullStart, tokenEnd, current, flags);
                    }
                    if (includePrecedingTokenAtEndPosition != null && tokenEnd == position)
                    {
                        var prevToken = sourceFile.GetOrCreateToken(token, tokenFullStart, tokenEnd, current, flags);
                        if (includePrecedingTokenAtEndPosition(prevToken))
                        {
                            return prevToken;
                        }
                    }
                    s.left = tokenEnd;
                    scanner.Scan();
                }
                return current;
            }
            current = s.next;
            s.left = current.Pos();
            s.nodeAfterLeft = null;
            s.next = null;
        }
    }

    internal static int getPosition(Node node, SourceFile sourceFile, bool allowPositionInLeadingTrivia)
    {
        if (allowPositionInLeadingTrivia)
        {
            return node.Pos();
        }
        return ScannerUtil.GetTokenPosOfNode(node, sourceFile, true /*includeJSDoc*/);
    }

    private sealed class rightmostNodeState
    {
        internal Node next;

        internal Node visitNode(Node node, NodeVisitor _)
        {
            if (node != null)
            {
                next = node;
            }
            return node;
        }

        internal NodeList visitNodes(NodeList nodeList, NodeVisitor visitor)
        {
            if (nodeList != null)
            {
                var rightmost = FindLastVisibleNode(nodeList.Nodes);
                if (rightmost != null)
                {
                    next = rightmost;
                }
            }
            return nodeList;
        }
    }

    internal static Node findRightmostNode(Node node)
    {
        var s = new rightmostNodeState();
        var current = node;
        var visitor = getNodeVisitor(s.visitNode, s.visitNodes);

        while (true)
        {
            current.VisitEachChild(visitor);
            if (s.next == null)
            {
                return current;
            }
            current = s.next;
            s.next = null;
        }
    }

    public static void VisitEachChildAndJSDoc(
        Node node,
        SourceFile sourceFile,
        Func<Node, NodeVisitor, Node> visitNode,
        Func<NodeList, NodeVisitor, NodeList> visitNodes) =>
        visitEachChildAndJSDoc(node, sourceFile, getNodeVisitor(visitNode, visitNodes));

    internal static void visitEachChildAndJSDoc(Node node, SourceFile sourceFile, NodeVisitor visitor)
    {
        foreach (var jsdoc in (ReadOnlySpan<Node>)node.JSDoc(sourceFile))
        {
            if (visitor.Hooks.VisitNode != null)
            {
                visitor.Hooks.VisitNode(jsdoc, visitor);
            }
            else
            {
                visitor.VisitNode(jsdoc);
            }
        }
        node.VisitEachChild(visitor);
    }

    internal const int comparisonLessThan = -1;
    internal const int comparisonEqualTo = 0;
    internal const int comparisonGreaterThan = 1;

    /// <summary>
    /// Finds the leftmost token satisfying `position &lt; token.End()`.
    /// If the leftmost token satisfying `position &lt; token.End()` is invalid, or if position
    /// is in the trivia of that leftmost token,
    /// we will find the rightmost valid token with `token.End() &lt;= position`.
    /// </summary>
    public static Node FindPrecedingToken(SourceFile sourceFile, int position) =>
        FindPrecedingTokenEx(sourceFile, position, null, false);

    /// <summary>The closures of Go's FindPrecedingTokenEx (`find` and its per-level visitNode/visitNodes).</summary>
    private sealed class precedingTokenFinder
    {
        internal SourceFile sourceFile;
        internal int position;
        internal bool excludeJSDoc;
        internal NodeVisitor visitor;

        // `foundChild` is the leftmost node that contains the target position.
        // `prevChild` is the last visited child of the current node.
        private Node foundChild;
        private Node prevChild;

        internal Node find(Node n)
        {
            if (IsNonWhitespaceToken(n) && n.Kind != Kind.EndOfFile)
            {
                return n;
            }

            foundChild = null;
            prevChild = null;
            visitEachChildAndJSDoc(n, sourceFile, visitor);

            if (foundChild != null)
            {
                var foundChild = this.foundChild; // the recursive calls below reset the field
                // Note that the span of a node's tokens is [getStartOfNode(node, ...), node.end).
                // Given that `position < child.end` and child has constituent tokens, we distinguish these cases:
                // 1) `position` precedes `child`'s tokens or `child` has no tokens (ie: in a comment or whitespace preceding `child`):
                // we need to find the last token in a previous child node or child tokens.
                // 2) `position` is within the same span: we recurse on `child`.
                var start = GetStartOfNode(foundChild, sourceFile, !excludeJSDoc /*includeJSDoc*/);
                var lookInPreviousChild = start >= position || // cursor in the leading trivia or preceding tokens
                    !isValidPrecedingNode(foundChild, sourceFile);
                if (lookInPreviousChild)
                {
                    if (position >= foundChild.Pos())
                    {
                        // Find jsdoc preceding the foundChild.
                        Node jsDoc = null;
                        ReadOnlySpan<Node> nodeJSDoc = n.JSDoc(sourceFile); // null (no JSDoc) → empty, like a nil Go slice
                        for (var i = nodeJSDoc.Length - 1; i >= 0; i--)
                        {
                            if (nodeJSDoc[i].Pos() >= foundChild.Pos())
                            {
                                jsDoc = nodeJSDoc[i];
                                break;
                            }
                        }
                        if (jsDoc != null)
                        {
                            if (!excludeJSDoc && position < jsDoc.End())
                            {
                                return find(jsDoc);
                            }
                            else
                            {
                                return findRightmostValidToken(jsDoc.End(), sourceFile, n, position, excludeJSDoc);
                            }
                        }
                        return findRightmostValidToken(foundChild.Pos(), sourceFile, n, -1 /*position*/, excludeJSDoc);
                    }
                    else
                    {
                        // Answer is in tokens between two visited children.
                        return findRightmostValidToken(foundChild.Pos(), sourceFile, n, position, excludeJSDoc);
                    }
                }
                else
                {
                    // position is in [foundChild.getStart(), foundChild.End): recur.
                    return find(foundChild);
                }
            }

            // We have two cases here: either the position is at the end of the file,
            // or the desired token is in the unvisited trailing tokens of the current node.
            if (position >= n.End())
            {
                return findRightmostValidToken(n.End(), sourceFile, n, -1 /*position*/, excludeJSDoc);
            }
            else
            {
                return findRightmostValidToken(n.End(), sourceFile, n, position, excludeJSDoc);
            }
        }

        internal Node visitNode(Node node, NodeVisitor _)
        {
            // skip synthesized nodes (that will exist now because of jsdoc handling)
            if (node == null || (node.Flags & NodeFlags.Reparsed) != 0)
            {
                return node;
            }
            if (foundChild != null)
            {
                // We cannot abort visiting children, so once the desired child is found, we do nothing.
                return node;
            }
            if (position < node.End() && (prevChild == null || prevChild.End() <= position))
            {
                foundChild = node;
            }
            else
            {
                prevChild = node;
            }
            return node;
        }

        internal NodeList visitNodes(NodeList nodeList, NodeVisitor _)
        {
            if (foundChild != null)
            {
                return nodeList;
            }
            if (nodeList != null && nodeList.Nodes.Length > 0)
            {
                var nodes = nodeList.Nodes;
                var (index, match) = CoreUtil.BinarySearchUniqueFunc<Node>(nodes, (middle, _) =>
                {
                    // synthetic jsdoc nodes should have jsdocNode.End() <= n.Pos()
                    if ((nodes[middle].Flags & NodeFlags.Reparsed) != 0)
                    {
                        return comparisonLessThan;
                    }
                    if (position < nodes[middle].End())
                    {
                        if (middle == 0 || position >= nodes[middle - 1].End())
                        {
                            return comparisonEqualTo;
                        }
                        return comparisonGreaterThan;
                    }
                    return comparisonLessThan;
                });

                if (match)
                {
                    foundChild = nodes[index];
                }

                var validLookupIndex = match ? index - 1 : nodes.Length - 1;
                for (var i = validLookupIndex; i >= 0; i--)
                {
                    if ((nodes[i].Flags & NodeFlags.Reparsed) != 0)
                    {
                        continue;
                    }
                    if (prevChild == null)
                    {
                        prevChild = nodes[i];
                    }
                }
            }
            return nodeList;
        }
    }

    public static Node FindPrecedingTokenEx(SourceFile sourceFile, int position, Node startNode, bool excludeJSDoc)
    {
        var finder = new precedingTokenFinder { sourceFile = sourceFile, position = position, excludeJSDoc = excludeJSDoc };
        finder.visitor = getNodeVisitor(finder.visitNode, finder.visitNodes);

        Node node;
        if (startNode != null)
        {
            node = startNode;
        }
        else
        {
            node = sourceFile.AsNode();
        }
        var result = finder.find(node);
        if (result != null && IsWhitespaceOnlyJsxText(result))
        {
            throw new InvalidOperationException("Expected result to be a non-whitespace token.");
        }
        return result;
    }

    internal static bool isValidPrecedingNode(Node node, SourceFile sourceFile)
    {
        if (node.Kind == Kind.EndOfFile)
        {
            return ((ReadOnlySpan<Node>)node.JSDoc(sourceFile)).Length > 0;
        }
        var start = GetStartOfNode(node, sourceFile, false /*includeJSDoc*/);
        var width = node.End() - start;
        return !(IsWhitespaceOnlyJsxText(node) || width == 0);
    }

    public static int GetStartOfNode(Node node, SourceFile file, bool includeJSDoc) =>
        ScannerUtil.GetTokenPosOfNode(node, file, includeJSDoc);

    /// <summary>The closures of Go's findRightmostValidToken (`find` and its per-level visitors).</summary>
    private sealed class rightmostValidTokenFinder
    {
        internal SourceFile sourceFile;
        internal Node containingNode;
        internal int position;
        internal bool excludeJSDoc;
        internal NodeVisitor visitor;

        // Per-level state of `find`.
        private int endPos;
        private Node rightmostValidNode;
        private readonly List<Node> rightmostVisitedNodes = new(1); // Nodes after the last valid node.
        private bool hasChildren;

        internal Node find(Node n, int endPos)
        {
            while (true)
            {
                if (n == null)
                {
                    return null;
                }
                if (IsNonWhitespaceToken(n))
                {
                    return n;
                }

                this.endPos = endPos;
                rightmostValidNode = null;
                rightmostVisitedNodes.Clear();
                hasChildren = false;
                visitEachChildAndJSDoc(n, sourceFile, visitor);

                // Three cases:
                // 1. The answer is a token of `rightmostValidNode`.
                // 2. The answer is one of the unvisited tokens that occur after the rightmost valid node.
                // 3. The current node is a childless, token-less node. The answer is the current node.

                // Case 2: Look at unvisited trailing tokens that occur in between the rightmost visited nodes.
                if (!shouldSkipChild(n))
                {
                    // JSDoc nodes don't include trivia tokens as children.
                    int startPos;
                    if (rightmostValidNode != null)
                    {
                        startPos = rightmostValidNode.End();
                    }
                    else
                    {
                        startPos = n.Pos();
                    }
                    var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, startPos);
                    List<Node> tokens = null;
                    foreach (var visitedNode in rightmostVisitedNodes)
                    {
                        // Trailing tokens that occur before this node.
                        while (startPos < Math.Min(visitedNode.Pos(), position))
                        {
                            var token = scanNavigationToken(scanner, n);
                            var tokenStart = scanner.TokenStart();
                            if (tokenStart >= Math.Min(visitedNode.Pos(), position))
                            {
                                break;
                            }
                            var tokenFullStart = scanner.TokenFullStart();
                            var tokenEnd = scanner.TokenEnd();
                            startPos = tokenEnd;
                            var flags = scanner.TokenFlags();
                            (tokens ??= []).Add(sourceFile.GetOrCreateToken(token, tokenFullStart, tokenEnd, n, flags));
                            scanner.Scan();
                        }
                        startPos = visitedNode.End();
                        scanner.ResetPos(startPos);
                        scanner.Scan();
                    }
                    // Trailing tokens after last visited node.
                    while (startPos < Math.Min(endPos, position))
                    {
                        var token = scanNavigationToken(scanner, n);
                        var tokenStart = scanner.TokenStart();
                        if (tokenStart >= Math.Min(endPos, position))
                        {
                            break;
                        }
                        var tokenFullStart = scanner.TokenFullStart();
                        var tokenEnd = scanner.TokenEnd();
                        startPos = tokenEnd;
                        var flags = scanner.TokenFlags();
                        (tokens ??= []).Add(sourceFile.GetOrCreateToken(token, tokenFullStart, tokenEnd, n, flags));
                        scanner.Scan();
                    }

                    if (tokens != null)
                    {
                        var lastToken = tokens.Count - 1;
                        // Find preceding valid token.
                        for (var i = lastToken; i >= 0; i--)
                        {
                            if (!IsWhitespaceOnlyJsxText(tokens[i]))
                            {
                                return tokens[i];
                            }
                        }
                    }
                }

                // Case 3: childless node.
                if (!hasChildren)
                {
                    if (n != containingNode)
                    {
                        return n;
                    }
                    return null;
                }
                // Case 1: recur on rightmostValidNode.
                if (rightmostValidNode != null)
                {
                    endPos = rightmostValidNode.End();
                }
                // Go: `return find(rightmostValidNode, endPos)` (a tail call, written as a loop).
                n = rightmostValidNode;
            }
        }

        private bool shouldVisitNode(Node node) =>
            // Node is synthetic or out of the desired range: don't visit it.
            !((node.Flags & NodeFlags.Reparsed) != 0 ||
                node.End() > endPos || GetStartOfNode(node, sourceFile, !excludeJSDoc /*includeJSDoc*/) >= position);

        internal Node visitNode(Node node, NodeVisitor _)
        {
            if (node == null || (node.Flags & NodeFlags.Reparsed) != 0)
            {
                return node;
            }
            hasChildren = true;
            if (!shouldVisitNode(node))
            {
                return node;
            }
            rightmostVisitedNodes.Add(node);
            if (isValidPrecedingNode(node, sourceFile))
            {
                rightmostValidNode = node;
                rightmostVisitedNodes.Clear();
            }
            return node;
        }

        internal NodeList visitNodes(NodeList nodeList, NodeVisitor _)
        {
            if (nodeList != null && nodeList.Nodes.Length > 0)
            {
                hasChildren = true;
                var (index, _) = CoreUtil.BinarySearchUniqueFunc<Node>(nodeList.Nodes, (middle, node) =>
                {
                    if (node.End() > endPos)
                    {
                        return comparisonGreaterThan;
                    }
                    return comparisonLessThan;
                });
                var validIndex = -1;
                for (var i = index - 1; i >= 0; i--)
                {
                    if (!shouldVisitNode(nodeList.Nodes[i]))
                    {
                        continue;
                    }
                    if (isValidPrecedingNode(nodeList.Nodes[i], sourceFile))
                    {
                        validIndex = i;
                        rightmostValidNode = nodeList.Nodes[i];
                        break;
                    }
                }
                for (var i = validIndex + 1; i < index; i++)
                {
                    if (!shouldVisitNode(nodeList.Nodes[i]))
                    {
                        continue;
                    }
                    rightmostVisitedNodes.Add(nodeList.Nodes[i]);
                }
            }
            return nodeList;
        }
    }

    /// <summary>
    /// Looks for rightmost valid token in the range [startPos, endPos).
    /// If position is >= 0, looks for rightmost valid token that precedes or touches that position.
    /// </summary>
    internal static Node findRightmostValidToken(int endPos, SourceFile sourceFile, Node containingNode, int position, bool excludeJSDoc)
    {
        if (position == -1)
        {
            position = containingNode.End();
        }
        var finder = new rightmostValidTokenFinder
        {
            sourceFile = sourceFile,
            containingNode = containingNode,
            position = position,
            excludeJSDoc = excludeJSDoc,
        };
        finder.visitor = getNodeVisitor(finder.visitNode, finder.visitNodes);
        return finder.find(containingNode, endPos);
    }

    /// <summary>The closures of Go's FindNextToken.</summary>
    private sealed class nextTokenFinder
    {
        internal Node previousToken;
        internal SourceFile file;
        internal NodeVisitor visitor;

        // Node that contains `previousToken` or occurs immediately after it.
        private Node foundNode;

        internal Node find(Node n)
        {
            if (IsTokenKind(n.Kind) && n.Pos() == previousToken.End())
            {
                // this is token that starts at the end of previous token - return it
                return n;
            }
            foundNode = null;
            visitEachChildAndJSDoc(n, file, visitor);
            // Cases:
            // 1. no answer exists
            // 2. answer is an unvisited token
            // 3. answer is in the visited found node

            // Case 3: look for the next token inside the found node.
            if (foundNode != null)
            {
                return find(foundNode);
            }
            var startPos = previousToken.End();
            // Case 2: look for the next token directly.
            if (startPos >= n.Pos() && startPos < n.End())
            {
                var scanner = ScannerUtil.GetScannerForSourceFile(file, startPos);
                var token = scanner.Token();
                var tokenFullStart = scanner.TokenFullStart();
                var tokenEnd = scanner.TokenEnd();
                var flags = scanner.TokenFlags();
                // Use tokenFullStart (which includes leading trivia) to match TS's
                // findNextToken behavior where `n.pos === previousToken.end` is checked
                // (TS's pos includes trivia, same as Go's Pos()/tokenFullStart).
                if (tokenFullStart == previousToken.End())
                {
                    return file.GetOrCreateToken(token, tokenFullStart, tokenEnd, n, flags);
                }
                // Go formats the Kind with %s, which prints its String() name.
                throw new InvalidOperationException($"Expected to find next token at {previousToken.End()}, got token {token.String()} at {tokenFullStart}");
            }
            // Case 3: no answer.
            return null;
        }

        internal Node visitNode(Node node, NodeVisitor _)
        {
            if (node != null && (node.Flags & NodeFlags.Reparsed) == 0 &&
                node.Pos() <= previousToken.End() && node.End() > previousToken.End())
            {
                foundNode = node;
            }
            return node;
        }

        internal NodeList visitNodes(NodeList nodeList, NodeVisitor _)
        {
            if (nodeList != null && nodeList.Nodes.Length > 0 && foundNode == null)
            {
                var nodes = nodeList.Nodes;
                var (index, match) = CoreUtil.BinarySearchUniqueFunc<Node>(nodes, (_, node) =>
                {
                    if ((node.Flags & NodeFlags.Reparsed) != 0)
                    {
                        return comparisonLessThan;
                    }
                    if (node.Pos() > previousToken.End())
                    {
                        return comparisonGreaterThan;
                    }
                    if (node.End() <= previousToken.Pos())
                    {
                        return comparisonLessThan;
                    }
                    return comparisonEqualTo;
                });
                if (match)
                {
                    foundNode = nodes[index];
                }
            }
            return nodeList;
        }
    }

    public static Node FindNextToken(Node previousToken, Node parent, SourceFile file)
    {
        var finder = new nextTokenFinder { previousToken = previousToken, file = file };
        finder.visitor = getNodeVisitor(finder.visitNode, finder.visitNodes);
        return finder.find(parent);
    }

    internal static NodeVisitor getNodeVisitor(
        Func<Node, NodeVisitor, Node> visitNode,
        Func<NodeList, NodeVisitor, NodeList> visitNodes)
    {
        Func<Node, NodeVisitor, Node> wrappedVisitNode = null;
        Func<NodeList, NodeVisitor, NodeList> wrappedVisitNodes = null;
        if (visitNode != null)
        {
            wrappedVisitNode = (n, v) =>
            {
                if (IsJSDocSingleCommentNodeComment(n))
                {
                    return n;
                }
                return visitNode(n, v);
            };
        }

        if (visitNodes != null)
        {
            wrappedVisitNodes = (n, v) =>
            {
                if (IsJSDocSingleCommentNodeList(n))
                {
                    return n;
                }
                return visitNodes(n, v);
            };
        }

        return NewNodeVisitor(CoreUtil.Identity, null, new NodeVisitorHooks
        {
            VisitNode = wrappedVisitNode,
            VisitToken = wrappedVisitNode,
            VisitNodes = wrappedVisitNodes,
            VisitModifiers = (modifiers, visitor) =>
            {
                if (modifiers != null)
                {
                    // Go: wrappedVisitNodes(&modifiers.NodeList, visitor); ModifierList derives from NodeList here.
                    wrappedVisitNodes(modifiers, visitor);
                }
                return modifiers;
            },
        });
    }

    internal static bool shouldSkipChild(Node node) =>
        node.Kind == Kind.JSDoc ||
        node.Kind == Kind.JSDocText ||
        node.Kind == Kind.JSDocTypeLiteral ||
        node.Kind == Kind.JSDocSignature ||
        IsJSDocLinkLike(node) ||
        IsJSDocTag(node);

    /// <summary>The closure of Go's FindChildOfKind.</summary>
    private sealed class childOfKindFinder
    {
        internal Node containingNode;
        internal Kind kind;
        internal SourceFile sourceFile;
        internal Scanner scan;
        internal int lastNodePos;
        internal Node foundChild;

        internal bool visitNode(Node node)
        {
            if (node == null || (node.Flags & NodeFlags.Reparsed) != 0)
            {
                return false;
            }
            // Look for child in preceding tokens.
            var startPos = lastNodePos;
            while (startPos < node.Pos())
            {
                var tokenKind = scan.Token();
                var tokenEnd = scan.TokenEnd();
                if (tokenKind == kind)
                {
                    var tokenFullStart = scan.TokenFullStart();
                    var flags = scan.TokenFlags();
                    foundChild = sourceFile.GetOrCreateToken(tokenKind, tokenFullStart, tokenEnd, containingNode, flags);
                    return true;
                }
                startPos = tokenEnd;
                scan.Scan();
            }

            if (node.Kind == kind)
            {
                foundChild = node;
                return true;
            }

            lastNodePos = node.End();
            scan.ResetPos(lastNodePos);
            return false;
        }
    }

    /// <summary>
    /// FindChildOfKind searches for a child node or token of the specified kind within a containing node.
    /// This function scans through both AST nodes and intervening tokens to find the first match.
    /// </summary>
    public static Node FindChildOfKind(Node containingNode, Kind kind, SourceFile sourceFile)
    {
        var finder = new childOfKindFinder { containingNode = containingNode, kind = kind, sourceFile = sourceFile };
        finder.lastNodePos = containingNode.Pos();
        finder.scan = ScannerUtil.GetScannerForSourceFile(sourceFile, finder.lastNodePos);
        var scan = finder.scan;

        ForEachChildAndJSDoc(containingNode, sourceFile, finder.visitNode);

        if (finder.foundChild != null)
        {
            return finder.foundChild;
        }

        // Look for child in trailing tokens.
        var startPos = finder.lastNodePos;
        while (startPos < containingNode.End())
        {
            var tokenKind = scan.Token();
            var tokenEnd = scan.TokenEnd();
            if (tokenKind == kind)
            {
                var tokenFullStart = scan.TokenFullStart();
                var flags = scan.TokenFlags();
                var token = sourceFile.GetOrCreateToken(tokenKind, tokenFullStart, tokenEnd, containingNode, flags);
                return token;
            }
            startPos = tokenEnd;
            scan.Scan();
        }
        return null;
    }
}
