// Ported from TypeScript v7.1.2: tsc/internal/printer/changetrackerwriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;

namespace TsSharp.Printing;

/// <summary>
/// Go embeds <c>textWriter</c>; embedding is composition (promoted methods run on the inner writer), so the inner
/// writer is a field here and every EmitTextWriter method is forwarded explicitly.
/// </summary>
public sealed class ChangeTrackerWriter : EmitTextWriter, IGrowableWriter
{
    internal readonly textWriter textWriter = new();
    internal int lastNonTriviaPosition;
    // Go: map[triviaPositionKey]int where triviaPositionKey is *ast.Node | *ast.NodeList (pointer identity).
    internal readonly Dictionary<object, int> pos = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<object, int> end = new(ReferenceEqualityComparer.Instance);

    internal ChangeTrackerWriter()
    {
    }

    public PrintHandlers GetPrintHandlers()
    {
        return new PrintHandlers
        {
            OnBeforeEmitNode = nodeOpt =>
            {
                if (nodeOpt != null)
                {
                    setPos(nodeOpt);
                }
            },
            OnAfterEmitNode = nodeOpt =>
            {
                if (nodeOpt != null)
                {
                    setEnd(nodeOpt);
                }
            },
            OnBeforeEmitNodeList = nodesOpt =>
            {
                if (nodesOpt != null)
                {
                    setPos(nodesOpt);
                }
            },
            OnAfterEmitNodeList = nodesOpt =>
            {
                if (nodesOpt != null)
                {
                    setEnd(nodesOpt);
                }
            },
            OnBeforeEmitToken = nodeOpt =>
            {
                if (nodeOpt != null)
                {
                    setPos(nodeOpt);
                }
            },
            OnAfterEmitToken = nodeOpt =>
            {
                if (nodeOpt != null)
                {
                    setEnd(nodeOpt);
                }
            },
        };
    }

    internal void setPos(object node)
    {
        pos[node] = lastNonTriviaPosition;
    }

    internal void setEnd(object node)
    {
        end[node] = lastNonTriviaPosition;
    }

    internal int getPos(object node) => pos.TryGetValue(node, out var p) ? p : 0;

    internal int getEnd(object node) => end.TryGetValue(node, out var e) ? e : 0;

    internal void setLastNonTriviaPosition(ReadOnlySpan<char> s, bool force)
    {
        if (force || skipTriviaOf(s) != s.Length)
        {
            lastNonTriviaPosition = textWriter.GetTextPos();
            // trim trailing whitespaces
            var p = s.Length;
            while (p > 0)
            {
                // UTF16: whitespace-like characters are all BMP, so decoding the last code unit is equivalent to
                // utf8.DecodeLastRuneInString (a trailing low surrogate is never whitespace).
                var r = s[p - 1];
                if (StringUtil.IsWhiteSpaceLike(r))
                {
                    p--;
                }
                else
                {
                    break;
                }
            }
            lastNonTriviaPosition -= s.Length - p;
        }
    }

    /// <summary>
    /// Go: <c>scanner.SkipTrivia(s, 0)</c>. PERF: the scanner works on strings, so the written span is only materialized
    /// when its first character could start trivia (same set as scanner.couldStartTrivia); otherwise the result is 0.
    /// </summary>
    private static int skipTriviaOf(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty)
        {
            return 0;
        }
        var ch = s[0];
        switch (ch)
        {
            case '\r':
            case '\n':
            case '\t':
            case '\v':
            case '\f':
            case ' ':
            case '/':
            case '<':
            case '|':
            case '=':
            case '>':
            case '#':
                return ScannerUtil.SkipTrivia(s.ToString(), 0);
            default:
                if (ch > 0x7F)
                {
                    return ScannerUtil.SkipTrivia(s.ToString(), 0);
                }
                return 0;
        }
    }

    public Node AssignPositionsToNode(Node node, NodeFactory factory)
    {
        NodeVisitor visitor = null;
        visitor = new NodeVisitor
        {
            Visit = n => assignPositionsToNodeWorker(n, visitor),
            Factory = factory,
            Hooks = new NodeVisitorHooks
            {
                VisitNode = assignPositionsToNodeWorker,
                VisitNodes = assignPositionsToNodeArray,
                VisitToken = assignPositionsToNodeWorker,
                VisitModifiers = (modifiers, v) =>
                {
                    if (modifiers != null)
                    {
                        var newNodeList = assignPositionsToNodeArray(modifiers, v);
                        // Return a new ModifierList so that VisitEachChild/Update detects the
                        // change and creates a new node with reassigned child positions.
                        return factory.NewModifierList(newNodeList.Nodes);
                    }
                    return modifiers;
                },
            },
        };
        return assignPositionsToNodeWorker(node, visitor);
    }

    internal Node assignPositionsToNodeWorker(Node node, NodeVisitor v)
    {
        if (node == null)
        {
            return node;
        }
        var visited = node.VisitEachChild(v);
        // Assigning positions must not mutate the caller's node: it may be printed again (a change in a
        // content-mapped file is formatted once per virtual projection of its insertion point), and a node
        // that has acquired positions is printed by reading text back out of the source file. VisitEachChild
        // returns a fresh node only when a child changed, so clone whenever it hands back the input.
        var newNode = visited;
        if (visited == node)
        {
            newNode = visited.Clone(v.Factory);
        }
        newNode.ForEachChild(child =>
        {
            child.Parent = newNode;
            return false;
        });
        newNode.Loc = CoreUtil.NewTextRange(getPos(node), getEnd(node));
        return newNode;
    }

    internal NodeList assignPositionsToNodeArray(NodeList nodes, NodeVisitor v)
    {
        var visited = v.VisitNodes(nodes);
        if (visited == null)
        {
            return visited;
        }
        if (nodes == null)
        {
            // Debug.assert(nodes);
            throw new InvalidOperationException("if nodes is nil, visited should not be nil");
        }
        // clone nodearray if necessary
        var nodeArray = visited;
        if (visited == nodes)
        {
            nodeArray = visited.Clone(v.Factory);
        }

        nodeArray.Loc = CoreUtil.NewTextRange(getPos(nodes), getEnd(nodes));
        return nodeArray;
    }

    /// <summary>Go: promoted from the embedded textWriter.</summary>
    public void Grow(int n) => textWriter.Grow(n);

    public void Write(ReadOnlySpan<char> text)
    {
        textWriter.Write(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteTrailingSemicolon(ReadOnlySpan<char> text)
    {
        textWriter.WriteTrailingSemicolon(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteComment(ReadOnlySpan<char> text) => textWriter.WriteComment(text);

    public void WriteKeyword(ReadOnlySpan<char> text)
    {
        textWriter.WriteKeyword(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteOperator(ReadOnlySpan<char> text)
    {
        textWriter.WriteOperator(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WritePunctuation(ReadOnlySpan<char> text)
    {
        textWriter.WritePunctuation(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteSpace(ReadOnlySpan<char> text)
    {
        textWriter.WriteSpace(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteStringLiteral(ReadOnlySpan<char> text)
    {
        textWriter.WriteStringLiteral(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteParameter(ReadOnlySpan<char> text)
    {
        textWriter.WriteParameter(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteProperty(ReadOnlySpan<char> text)
    {
        textWriter.WriteProperty(text);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol)
    {
        textWriter.WriteSymbol(text, symbol);
        setLastNonTriviaPosition(text, false);
    }

    public void WriteLine() => textWriter.WriteLine();

    public void WriteLineForce(bool force) => textWriter.WriteLineForce(force);

    public void IncreaseIndent() => textWriter.IncreaseIndent();

    public void DecreaseIndent() => textWriter.DecreaseIndent();

    public void Clear()
    {
        textWriter.Clear();
        lastNonTriviaPosition = 0;
    }

    public string String() => textWriter.String();

    public override string ToString() => textWriter.String();

    public void RawWrite(ReadOnlySpan<char> s)
    {
        textWriter.RawWrite(s);
        setLastNonTriviaPosition(s, false);
    }

    public void WriteLiteral(ReadOnlySpan<char> s)
    {
        textWriter.WriteLiteral(s);
        setLastNonTriviaPosition(s, true);
    }

    public int GetTextPos() => textWriter.GetTextPos();

    public int GetLine() => textWriter.GetLine();

    public int GetColumn() => textWriter.GetColumn();

    public int GetIndent() => textWriter.GetIndent();

    public bool IsAtStartOfLine() => textWriter.IsAtStartOfLine();

    public bool HasTrailingComment() => textWriter.HasTrailingComment();

    public bool HasTrailingWhitespace() => textWriter.HasTrailingWhitespace();
}

public static partial class PrinterUtil
{
    public static ChangeTrackerWriter NewChangeTrackerWriter(string newline, int indentSize)
    {
        // TODO: Callers passing -1 should pass actual indent options once indent-related formatting is ported.
        if (indentSize < 0)
        {
            indentSize = defaultIndentSize;
        }
        var ctw = new ChangeTrackerWriter();
        ctw.textWriter.newLine = newline;
        ctw.textWriter.indentSize = indentSize;
        ctw.lastNonTriviaPosition = 0;
        ctw.textWriter.Clear();
        return ctw;
    }
}
