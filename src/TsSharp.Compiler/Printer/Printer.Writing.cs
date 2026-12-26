// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (low-level writing, line terminators, comment ranges,
// emit-behavior predicates, tokens/keywords)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.ListFormat;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Low-level writing
    //

    internal void writeAs(ReadOnlySpan<char> text, WriteKind writeKind)
    {
        switch (writeKind)
        {
            case WriteKind.None:
                writer.Write(text);
                break;
            case WriteKind.Parameter:
                writeParameter(text);
                break;
            case WriteKind.Keyword:
                writeKeyword(text);
                break;
            case WriteKind.Operator:
                writeOperator(text);
                break;
            case WriteKind.Property:
                writeProperty(text);
                break;
            case WriteKind.Punctuation:
                writePunctuation(text);
                break;
            case WriteKind.StringLiteral:
                writer.WriteStringLiteral(text);
                break;
            case WriteKind.Comment:
                writeComment(text);
                break;
            case WriteKind.Literal:
                writeLiteral(text);
                break;
            default:
                throw new InvalidOperationException("unexpected printer.WriteKind: " + (int)writeKind);
        }
    }

    internal void write(ReadOnlySpan<char> text)
    {
        if (plainWriter != null && writeKind != WriteKind.Comment)
        {
            plainWriter.Write(text);
        }
        else
        {
            writeAs(text, writeKind);
        }
    }

    // PERF: a textWriter treats everything but comments and line ends alike. It writes all files, and its methods are called directly.

    internal WriteKind setWriteKind(WriteKind kind)
    {
        var previous = writeKind;
        writeKind = kind;
        return previous;
    }

    internal void writeSymbol(ReadOnlySpan<char> text, Symbol optSymbol)
    {
        if (optSymbol == null)
        {
            write(text);
        }
        else
        {
            writer.WriteSymbol(text, optSymbol);
        }
    }

    internal void writeLiteral(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WriteLiteral(text);
        }
    }

    internal void writePunctuation(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WritePunctuation(text);
        }
    }

    internal void writeOperator(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WriteOperator(text);
        }
    }

    internal void writeKeyword(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WriteKeyword(text);
        }
    }

    internal void writeProperty(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WriteProperty(text);
        }
    }

    internal void writeParameter(ReadOnlySpan<char> text)
    {
        if (plainWriter != null)
        {
            plainWriter.Write(text);
        }
        else
        {
            writer.WriteParameter(text);
        }
    }

    internal void writeComment(ReadOnlySpan<char> text) => writer.WriteComment(text);

    internal void writeSpace()
    {
        if (plainWriter != null)
        {
            plainWriter.Write(" ");
        }
        else
        {
            writer.WriteSpace(" ");
        }
    }

    internal void writeLine() => writer.WriteLine();

    internal void writeLineRepeat(int count)
    {
        for (var i = 0; i < count; i++)
        {
            writeLine();
        }
    }

    internal void writeLines(string text)
    {
        var lines = StringUtil.SplitLines(text);
        var indentation = StringUtil.GuessIndentation(lines);
        foreach (var l in lines)
        {
            ReadOnlySpan<char> line = l;
            if (indentation > 0)
            {
                line = line[indentation..];
            }
            if (line.Length > 0)
            {
                writeLine();
                write(line);
            }
        }
    }

    internal void writeTrailingSemicolon() => writer.WriteTrailingSemicolon(";");

    internal void increaseIndent() => writer.IncreaseIndent();

    internal void decreaseIndent() => writer.DecreaseIndent();

    internal void increaseIndentIf(bool indentRequested)
    {
        if (indentRequested)
        {
            increaseIndent();
        }
    }

    internal void decreaseIndentIf(bool indentRequested)
    {
        if (indentRequested)
        {
            decreaseIndent();
        }
    }

    internal void writeLineOrSpace(Node parentNode, Node prevChildNode, Node nextChildNode)
    {
        if (shouldEmitOnSingleLine(parentNode))
        {
            writeSpace();
        }
        else if (Options.PreserveSourceNewlines)
        {
            var lines = getLinesBetweenNodes(parentNode, prevChildNode, nextChildNode);
            if (lines > 0)
            {
                writeLineRepeat(lines);
            }
            else
            {
                writeSpace();
            }
        }
        else
        {
            writeLine();
        }
    }

    internal void writeLinesAndIndent(int lineCount, bool writeSpaceIfNotIndenting)
    {
        if (lineCount > 0)
        {
            increaseIndent();
            writeLineRepeat(lineCount);
        }
        else if (writeSpaceIfNotIndenting)
        {
            writeSpace();
        }
    }

    internal bool writeLineSeparatorsAndIndentBefore(Node node, Node parent)
    {
        if (Options.PreserveSourceNewlines)
        {
            var leadingNewlines = getLeadingLineTerminatorCount(parent, node, LFNone);
            if (leadingNewlines > 0)
            {
                writeLinesAndIndent(leadingNewlines, false /*writeSpaceIfNotIndenting*/);
                return true;
            }
        }
        return false;
    }

    internal void writeLineSeparatorsAfter(Node node, Node parent)
    {
        if (Options.PreserveSourceNewlines)
        {
            var trailingNewlines = getClosingLineTerminatorCount(parent, node, LFNone, CoreUtil.NewTextRange(-1, -1) /*childrenTextRange*/);
            if (trailingNewlines > 0)
            {
                writeLineRepeat(trailingNewlines);
            }
        }
    }

    internal int getLinesBetweenNodes(Node parent, Node node1, Node node2)
    {
        if (shouldElideIndentation(parent))
        {
            return 0;
        }

        parent = PrinterUtil.skipSynthesizedParentheses(parent);
        node1 = PrinterUtil.skipSynthesizedParentheses(node1);
        node2 = PrinterUtil.skipSynthesizedParentheses(node2);

        // Always use a newline for synthesized code if the synthesizer desires it.
        if (shouldEmitOnNewLine(node2, LFNone))
        {
            return 1;
        }

        if (currentSourceFile != null && !AstUtil.NodeIsSynthesized(parent) && !AstUtil.NodeIsSynthesized(node1) && !AstUtil.NodeIsSynthesized(node2))
        {
            if (Options.PreserveSourceNewlines)
            {
                // Captures are block locals, so the closure is allocated only on this path (C# allocates it on entry
                // to the scope that declares the captured variables).
                var n1 = node1;
                var n2 = node2;
                return getEffectiveLines(includeComments =>
                    PrinterUtil.getLinesBetweenRangeEndAndRangeStart(
                        n1.Loc,
                        n2.Loc,
                        currentSourceFile,
                        includeComments));
            }
            return PrinterUtil.rangeEndIsOnSameLineAsRangeStart(node1.Loc, node2.Loc, currentSourceFile) ? 0 : 1;
        }

        return 0;
    }

    internal int getEffectiveLines(Func<bool, int> getLineDifference)
    {
        // If 'preserveSourceNewlines' is disabled, we should never call this function
        // because it could be more expensive than alternative approximations.
        if (!Options.PreserveSourceNewlines)
        {
            throw new InvalidOperationException("Should not be called when preserveSourceNewlines is false");
        }
        // We start by measuring the line difference from a position to its adjacent comments,
        // so that this is counted as a one-line difference, not two:
        //
        //   node1;
        //   // NODE2 COMMENT
        //   node2;
        var lines = getLineDifference(true /*includeComments*/);
        if (lines == 0)
        {
            // However, if the line difference considering comments was 0, we might have this:
            //
            //   node1; // NODE2 COMMENT
            //   node2;
            //
            // in which case we should be ignoring node2's comment, so this too is counted as
            // a one-line difference, not zero.
            return getLineDifference(false /*includeComments*/);
        }
        return lines;
    }

    internal int getLeadingLineTerminatorCount(Node parentNode, Node firstChild, ListFormat format)
    {
        if ((format & LFPreserveLines) != 0 || Options.PreserveSourceNewlines)
        {
            if ((format & LFPreferNewLine) != 0)
            {
                return 1;
            }

            if (firstChild == null)
            {
                return parentNode == null || currentSourceFile != null && PrinterUtil.RangeIsOnSingleLine(parentNode.Loc, currentSourceFile) ? 0 : 1;
            }
            if (nextListElementPos > 0 && firstChild.Pos() == nextListElementPos)
            {
                // If this child starts at the beginning of a list item in a parent list, its leading
                // line terminators have already been written as the separating line terminators of the
                // parent list. Example:
                //
                // class Foo {
                //   constructor() {}
                //   public foo() {}
                // }
                //
                // The outer list is the list of class members, with one line terminator between the
                // constructor and the method. The constructor is written, the separating line terminator
                // is written, and then we start emitting the method. Its modifiers ([public]) constitute an inner
                // list, so we look for its leading line terminators. If we didn't know that we had already
                // written a newline as part of the parent list, it would appear that we need to write a
                // leading newline to start the modifiers.
                return 0;
            }
            if (firstChild.Kind == Kind.JsxText)
            {
                // JsxText will be written with its leading whitespace, so don't add more manually.
                return 0;
            }
            if (currentSourceFile != null && parentNode != null &&
                !AstUtil.PositionIsSynthesized(parentNode.Pos()) &&
                !AstUtil.NodeIsSynthesized(firstChild) &&
                (firstChild.Parent == null /*|| getOriginalNode(firstChild.Parent) == getOriginalNode(parentNode)*/))
            {
                if (Options.PreserveSourceNewlines)
                {
                    // Captures are block locals, so the closure is allocated only on this path.
                    var first = firstChild;
                    var parent = parentNode;
                    return getEffectiveLines(includeComments =>
                        PrinterUtil.getLinesBetweenPositionAndPrecedingNonWhitespaceCharacter(
                            first.Pos(),
                            parent.Pos(),
                            currentSourceFile,
                            includeComments));
                }
                return PrinterUtil.RangeStartPositionsAreOnSameLine(parentNode.Loc, firstChild.Loc, currentSourceFile) ? 0 : 1;
            }
            if (shouldEmitOnNewLine(firstChild, format))
            {
                return 1;
            }
        }
        return (format & LFMultiLine) != 0 ? 1 : 0;
    }

    internal int getSeparatingLineTerminatorCount(Node previousNode, Node nextNode, ListFormat format)
    {
        if ((format & LFPreserveLines) != 0 || Options.PreserveSourceNewlines)
        {
            if (previousNode == null || nextNode == null)
            {
                return 0;
            }
            if (nextNode.Kind == Kind.JsxText)
            {
                // JsxText will be written with its leading whitespace, so don't add more manually.
                return 0;
            }
            else if (currentSourceFile != null && !AstUtil.NodeIsSynthesized(previousNode) && !AstUtil.NodeIsSynthesized(nextNode))
            {
                if (Options.PreserveSourceNewlines && PrinterUtil.siblingNodePositionsAreComparable(emitContext, previousNode, nextNode))
                {
                    // Captures are block locals, so the closure is allocated only on this path.
                    var previous = previousNode;
                    var next = nextNode;
                    return getEffectiveLines(includeComments =>
                        PrinterUtil.getLinesBetweenRangeEndAndRangeStart(
                            previous.Loc,
                            next.Loc,
                            currentSourceFile,
                            includeComments));
                }
                else if (!Options.PreserveSourceNewlines && PrinterUtil.originalNodesHaveSameParent(emitContext, previousNode, nextNode))
                {
                    // If `preserveSourceNewlines` is `false` we do not intend to preserve the effective lines between the
                    // previous and next node. Instead we naively check whether nodes are on separate lines within the
                    // same node parent. If so, we intend to preserve a single line terminator. This is less precise and
                    // expensive than checking with `preserveSourceNewlines` as above, but the goal is not to preserve the
                    // effective source lines between two sibling nodes.
                    return PrinterUtil.rangeEndIsOnSameLineAsRangeStart(previousNode.Loc, nextNode.Loc, currentSourceFile) ? 0 : 1;
                }
                // If the two nodes are not comparable, add a line terminator based on the format that can indicate
                // whether new lines are preferred or not.
                return (format & LFPreferNewLine) != 0 ? 1 : 0;
            }
            else if (shouldEmitOnNewLine(previousNode, format) || shouldEmitOnNewLine(nextNode, format))
            {
                return 1;
            }
        }
        else if (shouldEmitOnNewLine(nextNode, LFNone))
        {
            return 1;
        }
        return (format & LFMultiLine) != 0 ? 1 : 0;
    }

    internal int getClosingLineTerminatorCount(Node parentNode, Node lastChild, ListFormat format, TextRange childrenTextRange)
    {
        if ((format & LFPreserveLines) != 0 || Options.PreserveSourceNewlines)
        {
            if ((format & LFPreferNewLine) != 0)
            {
                return 1;
            }
            if (lastChild == null)
            {
                return parentNode == null || currentSourceFile != null && PrinterUtil.RangeIsOnSingleLine(parentNode.Loc, currentSourceFile) ? 0 : 1;
            }
            if (currentSourceFile != null && parentNode != null && !AstUtil.PositionIsSynthesized(parentNode.Pos()) && !AstUtil.NodeIsSynthesized(lastChild) && (lastChild.Parent == null || lastChild.Parent == parentNode))
            {
                if (Options.PreserveSourceNewlines)
                {
                    // Go: greatestEnd(lastChild.End(), childrenTextRange) — a TextRange value always "has" an End.
                    var end = Math.Max(lastChild.End(), childrenTextRange.End);
                    // Captures are block locals, so the closure is allocated only on this path.
                    var parent = parentNode;
                    return getEffectiveLines(includeComments =>
                        PrinterUtil.getLinesBetweenPositionAndNextNonWhitespaceCharacter(
                            end,
                            parent.End(),
                            currentSourceFile,
                            includeComments));
                }
                return PrinterUtil.rangeEndPositionsAreOnSameLine(parentNode.Loc, lastChild.Loc, currentSourceFile) ? 0 : 1;
            }
            if (shouldEmitOnNewLine(lastChild, format))
            {
                return 1;
            }
        }
        if ((format & LFMultiLine) != 0 && (format & LFNoTrailingNewLine) == 0)
        {
            return 1;
        }
        return 0;
    }

    internal void writeCommentRange(CommentRange comment)
    {
        if (currentSourceFile == null)
        {
            return;
        }

        var text = currentSourceFile.Text();
        var lineMap = currentSourceFile.ECMALineMap();
        writeCommentRangeWorker(text, lineMap, comment.Kind, comment.TextRange);
    }

    internal void writeCommentRangeWorker(string text, int[] lineMap, Kind kind, TextRange loc)
    {
        if (kind == Kind.MultiLineCommentTrivia)
        {
            var indentSize = PrinterUtil.GetDefaultIndentSize();
            var firstLine = ScannerUtil.ComputeLineOfPosition(lineMap, loc.Pos);
            var lineCount = lineMap.Length;
            var firstCommentLineIndent = -1;
            var pos = loc.Pos;
            var currentLine = firstLine;
            for (; pos < loc.End; currentLine++)
            {
                int nextLineStart;
                if (currentLine + 1 == lineCount)
                {
                    nextLineStart = text.Length + 1;
                }
                else
                {
                    nextLineStart = lineMap[currentLine + 1];
                }

                if (pos != loc.Pos)
                {
                    // If we are not emitting first line, we need to write the spaces to adjust the alignment
                    if (firstCommentLineIndent == -1)
                    {
                        firstCommentLineIndent = PrinterUtil.calculateIndent(text, lineMap[firstLine], loc.Pos);
                    }

                    // These are number of spaces writer is going to write at current indent
                    var currentWriterIndentSpacing = writer.GetIndent() * indentSize;

                    // Number of spaces we want to be writing
                    // eg: Assume writer indent
                    // module m {
                    //         /* starts at character 9 this is line 1
                    //    * starts at character pos 4 line                        --1  = 8 - 8 + 3
                    //   More left indented comment */                            --2  = 8 - 8 + 2
                    //     class c { }
                    // }
                    // module m {
                    //     /* this is line 1 -- Assume current writer indent 8
                    //      * line                                                --3 = 8 - 4 + 5
                    //            More right indented comment */                  --4 = 8 - 4 + 11
                    //     class c { }
                    // }
                    var spacesToEmit = currentWriterIndentSpacing - firstCommentLineIndent + PrinterUtil.calculateIndent(text, pos, nextLineStart);
                    if (spacesToEmit > 0)
                    {
                        // Write indent size string ( in eg 1: = "", 2: "" , 3: string with 8 spaces 4: string with 12 spaces)
                        // and then the single spaces (in eg: 1: 3 spaces, 2: 2 spaces, 3: 1 space, 4: 3 spaces).
                        // PERF: Go writes getIndentString((spacesToEmit-single)/indentSize) followed by one RawWrite(" ")
                        // per remaining space; the writer state after a run of space-only RawWrites is the same as after
                        // one RawWrite of all of them, so they are written as one stack-buffered span.
                        writeSpaces(spacesToEmit);
                    }
                    else
                    {
                        // No spaces to emit write empty string
                        writer.RawWrite("");
                    }
                }

                // Write the comment line text
                var end = Math.Min(loc.End, nextLineStart);
                // UTF16: line breaks are BMP code units; Go decodes runes and stops at the first line break.
                for (var scan = pos; scan < end; scan++)
                {
                    if (StringUtil.IsLineBreak(text[scan]))
                    {
                        end = scan;
                        break;
                    }
                }
                var currentLineText = PrinterUtil.goTrimSpace(text.AsSpan(pos, end - pos));
                if (currentLineText.Length > 0)
                {
                    writeComment(currentLineText);
                    if (end != loc.End)
                    {
                        writeLine();
                    }
                }
                else
                {
                    // Empty string - make sure we write empty line
                    writer.WriteLineForce(true);
                }

                pos = nextLineStart;
            }
        }
        else
        {
            // Single line comment of style //....
            writeComment(text.AsSpan(loc.Pos, loc.End - loc.Pos));
        }
    }

    /// <summary>
    /// Go writes the alignment as RawWrite(getIndentString(n/indentSize)) followed by RawWrite(" ") per remaining space.
    /// Each RawWrite is observable only through the writer's state (text, line/pos bookkeeping, trailing-comment flag);
    /// RawWrite of only spaces leaves those identical when coalesced, except that Go writes "" (empty) for a zero-length
    /// indent string, which is a no-op for RawWrite as well.
    /// </summary>
    private void writeSpaces(int count)
    {
        if (count <= 0)
        {
            writer.RawWrite("");
            return;
        }
        Span<char> buffer = count <= 256 ? stackalloc char[count] : new char[count];
        buffer.Fill(' ');
        writer.RawWrite(buffer);
    }

    //
    // Custom emit behavior stubs (i.e., from `EmitNode`, `EmitFlags`, etc.)
    //

    internal bool shouldEmitComments(Node node)
    {
        return !commentsDisabled &&
            !AstUtil.IsSourceFile(node);
    }

    internal bool shouldWriteComment(CommentRange comment)
    {
        return !Options.OnlyPrintJSDocStyle ||
            currentSourceFile != null && PrinterUtil.isJSDocLikeText(currentSourceFile.Text(), comment) ||
            currentSourceFile != null && PrinterUtil.IsPinnedComment(currentSourceFile.Text(), comment);
    }

    internal bool shouldEmitIndented(Node node) => (emitContext.EmitFlags(node) & EFIndented) != 0;

    internal bool shouldElideIndentation(Node node) => (emitContext.EmitFlags(node) & EFNoIndentation) != 0;

    internal bool shouldEmitOnSingleLine(Node node) => (emitContext.EmitFlags(node) & EFSingleLine) != 0;

    internal bool shouldEmitOnMultipleLines(Node node) => (emitContext.EmitFlags(node) & EFMultiLine) != 0;

    internal bool shouldEmitBlockFunctionBodyOnSingleLine(Block body)
    {
        // We must emit a function body as a single-line body in the following case:
        // * The body has NodeEmitFlags.SingleLine specified.

        // We must emit a function body as a multi-line body in the following cases:
        // * The body is explicitly marked as multi-line.
        // * A non-synthesized body's start and end position are on different lines.
        // * Any statement in the body starts on a new line.

        if (shouldEmitOnSingleLine(body.AsNode()))
        {
            return true;
        }

        if (body.MultiLine)
        {
            return false;
        }

        if (!AstUtil.NodeIsSynthesized(body.AsNode()) && currentSourceFile != null && !PrinterUtil.RangeIsOnSingleLine(body.Loc, currentSourceFile))
        {
            return false;
        }

        if (getLeadingLineTerminatorCount(body.AsNode(), CoreUtil.FirstOrNil<Node>(body.Statements.Nodes), LFPreserveLines) > 0 ||
            getClosingLineTerminatorCount(body.AsNode(), CoreUtil.LastOrNil<Node>(body.Statements.Nodes), LFPreserveLines, body.Statements.Loc) > 0)
        {
            return false;
        }

        Node previousStatement = null;
        foreach (var statement in body.Statements.Nodes)
        {
            if (getSeparatingLineTerminatorCount(previousStatement, statement, LFPreserveLines) > 0)
            {
                return false;
            }

            previousStatement = statement;
        }

        return true;
    }

    internal bool shouldEmitOnNewLine(Node node, ListFormat format)
    {
        if ((emitContext.EmitFlags(node) & EFStartOnNewLine) != 0)
        {
            return true;
        }
        return (format & LFPreferNewLine) != 0;
    }

    internal bool shouldEmitSourceMaps(Node node)
    {
        return !sourceMapsDisabled &&
            sourceMapSource != null &&
            !AstUtil.IsSourceFile(node) &&
            !AstUtil.IsInJsonFile(node);
    }

    internal bool shouldEmitTokenSourceMaps(Kind token, int pos, Node contextNode, tokenEmitFlags flags)
    {
        // We don't emit source positions for most tokens as it tends to be quite noisy, however
        // we need to emit source positions for open and close braces so that tools like istanbul
        // can map branches for code coverage. However, we still omit brace source positions when
        // the output is a declaration file.
        return (flags & tefNoSourceMaps) == 0 &&
            shouldEmitSourceMaps(contextNode) &&
            !Options.OmitBraceSourceMapPositions && (token == Kind.OpenBraceToken || token == Kind.CloseBraceToken);
    }

    internal bool shouldEmitLeadingComments(Node node) => (emitContext.EmitFlags(node) & EFNoLeadingComments) == 0;

    internal bool shouldEmitTrailingComments(Node node) => (emitContext.EmitFlags(node) & EFNoTrailingComments) == 0;

    internal bool shouldEmitNestedComments(Node node) => (emitContext.EmitFlags(node) & EFNoNestedComments) == 0;

    internal bool shouldEmitDetachedComments(Node node)
    {
        if (!AstUtil.IsSourceFile(node))
        {
            return true;
        }

        var file = node.AsSourceFile();

        // Emit detached comment if there are no prologue directives or if the first node is synthesized.
        // The synthesized node will have no leading comment so some comments may be missed.
        return file.Statements.Nodes.Length == 0 ||
            !AstUtil.IsPrologueDirective(file.Statements.Nodes[0]) ||
            AstUtil.NodeIsSynthesized(file.Statements.Nodes[0]);
    }

    internal bool hasCommentsAtPosition(int pos)
    {
        if (currentSourceFile == null)
        {
            return false;
        }

        foreach (var _ in ScannerUtil.GetTrailingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pos + 1))
        {
            return true;
        }
        foreach (var _ in ScannerUtil.GetLeadingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pos + 1))
        {
            return true;
        }
        return false;
    }

    internal bool shouldEmitIndirectCall(Node node) => (emitContext.EmitFlags(node) & EFIndirectCall) != 0;

    internal bool shouldAllowTrailingComma(Node node, NodeList list)
    {
        if (currentSourceFile == null || currentSourceFile.ScriptKind == ScriptKind.JSON)
        {
            return false;
        }

        switch (node.Kind)
        {
            case Kind.ObjectLiteralExpression:
                return true;
            case Kind.ArrayLiteralExpression:
            case Kind.ArrowFunction:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.TaggedTemplateExpression:
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
            case Kind.NamedImports:
            case Kind.NamedExports:
            case Kind.ImportAttributes:
                return true;
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
                return list == node.TypeParameterList();
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
                return true;
            case Kind.CallExpression:
                return true;
            case Kind.NewExpression:
                return true;
        }

        return false;
    }

    //
    // Tokens/Keywords
    //

    internal int writeTokenText(Kind token, WriteKind writeKind, int pos)
    {
        // !!! emit leading and trailing comments
        // !!! emit leading and trailing source maps
        var tokenString = ScannerUtil.TokenToString(token);
        writeAs(tokenString, writeKind);
        if (AstUtil.PositionIsSynthesized(pos))
        {
            return pos;
        }
        else
        {
            return pos + tokenString.Length; // UTF16: token texts are ASCII
        }
    }

    internal int emitToken(Kind token, int pos, WriteKind writeKind, Node contextNode)
    {
        return emitTokenEx(token, pos, writeKind, contextNode, tefNone);
    }

    internal int emitTokenEx(Kind token, int pos, WriteKind writeKind, Node contextNode, tokenEmitFlags flags)
    {
        var (state, p) = enterToken(token, pos, contextNode, flags);
        p = writeTokenText(token, writeKind, p);
        exitToken(token, p, contextNode, state);
        return p;
    }

    internal void emitKeywordNode(Node node)
    {
        emitKeywordNodeEx(node, tefNone);
    }

    internal void emitKeywordNodeEx(Node node, tokenEmitFlags flags)
    {
        if (node == null)
        {
            return;
        }

        var state = enterTokenNode(node, flags);
        writeTokenText(node.Kind, WriteKind.Keyword, node.Pos());
        exitTokenNode(node, state);
    }

    internal void emitPunctuationNode(Node node)
    {
        emitPunctuationNodeEx(node, tefNone);
    }

    internal void emitPunctuationNodeEx(Node node, tokenEmitFlags flags)
    {
        if (node == null)
        {
            return;
        }

        var state = enterTokenNode(node, flags);
        writeTokenText(node.Kind, WriteKind.Punctuation, node.Pos());
        exitTokenNode(node, state);
    }

    internal void emitTokenNode(Node node)
    {
        emitTokenNodeEx(node, tefNone);
    }

    internal void emitTokenNodeEx(Node node, tokenEmitFlags flags)
    {
        if (node == null)
        {
            return;
        }

        if (AstUtil.IsKeywordKind(node.Kind))
        {
            emitKeywordNodeEx(node, flags);
        }
        else if (AstUtil.IsPunctuationKind(node.Kind))
        {
            emitPunctuationNodeEx(node, flags);
        }
        else
        {
            throw new InvalidOperationException("unexpected TokenNode: " + node.Kind.String());
        }
    }
}

public static partial class PrinterUtil
{
    /// <summary>
    /// Go: <c>strings.TrimSpace</c> (unicode.IsSpace). For UTF-16 code units, char.IsWhiteSpace covers exactly the same
    /// set (\t \n \v \f \r space U+0085 U+00A0 and the Unicode White_Space Z-category characters).
    /// </summary>
    internal static ReadOnlySpan<char> goTrimSpace(ReadOnlySpan<char> s)
    {
        var start = 0;
        while (start < s.Length && char.IsWhiteSpace(s[start]))
        {
            start++;
        }
        var end = s.Length;
        while (end > start && char.IsWhiteSpace(s[end - 1]))
        {
            end--;
        }
        return s[start..end];
    }
}
