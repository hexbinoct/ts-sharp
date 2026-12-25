// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (lists)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.Printing.ListFormat;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Lists
    //
    // Go passes method expressions such as `(*Printer).emitStatement`; here they are cached static delegates
    // (`s_emitStatement`, see Printer.Delegates.cs), so passing an emit callback never allocates.

    internal void emitList(Action<Printer, Node> emit, Node parentNode, NodeList children, ListFormat format)
    {
        if (shouldEmitOnMultipleLines(parentNode))
        {
            format |= LFPreferNewLine | LFIndented;
        }

        emitListRange(emit, parentNode, children, format, -1 /*start*/, -1 /*count*/);
    }

    internal void emitListRange(Action<Printer, Node> emit, Node parentNode, NodeList children, ListFormat format, int start, int count)
    {
        var isNil = children == null;

        var length = 0;
        if (!isNil)
        {
            length = children.Nodes.Length;
        }

        if (start < 0)
        {
            start = 0;
        }

        if (count < 0)
        {
            count = length - start;
        }

        if (isNil && (format & LFOptionalIfNil) != 0)
        {
            return;
        }

        var isEmpty = isNil || start >= length || count <= 0;
        if (isEmpty && (format & LFOptionalIfEmpty) != 0)
        {
            PrintHandlers.OnBeforeEmitNodeList?.Invoke(children);
            PrintHandlers.OnAfterEmitNodeList?.Invoke(children);
            return;
        }

        if ((format & LFBracketsMask) != 0)
        {
            writePunctuation(PrinterUtil.getOpeningBracket(format));
            if (isEmpty && !isNil)
            {
                emitTrailingComments(children.Pos(), commentSeparator.Before); // Emit comments within empty lists
            }
        }

        PrintHandlers.OnBeforeEmitNodeList?.Invoke(children);

        if (isEmpty)
        {
            // Write a line terminator if the parent node was multi-line
            if ((format & LFMultiLine) != 0 && !(Options.PreserveSourceNewlines && (parentNode == null || currentSourceFile != null && PrinterUtil.RangeIsOnSingleLine(parentNode.Loc, currentSourceFile))))
            {
                writeLine();
            }
            else if ((format & LFSpaceBetweenBraces) != 0 && (format & LFNoSpaceIfEmpty) == 0)
            {
                writeSpace();
            }
        }
        else
        {
            var end = Math.Min(start + count, length);

            emitListItems(emit, parentNode, children.Nodes.AsSpan().Slice(start, end - start), format, hasTrailingComma(parentNode, children), children.Loc);
        }

        PrintHandlers.OnAfterEmitNodeList?.Invoke(children);

        if ((format & LFBracketsMask) != 0)
        {
            if (isEmpty && !isNil)
            {
                emitLeadingComments(children.End(), false /*elided*/); // Emit comments within empty lists
            }
            writePunctuation(PrinterUtil.getClosingBracket(format));
        }
    }

    internal bool hasTrailingComma(Node parentNode, NodeList children)
    {
        // NodeList.HasTrailingComma() is unreliable on transformed nodes as some nodes may have been removed. In the event
        // we believe we may need to emit a trailing comma, we must first look to the respective node list on the original
        // node first.
        if (!children.HasTrailingComma())
        {
            return false;
        }

        var originalParent = emitContext.MostOriginal(parentNode);
        if (originalParent == parentNode)
        {
            // if this node is the original node, we can trust the result
            return true;
        }

        if (originalParent.Kind != parentNode.Kind)
        {
            // if the original node is some other kind of node, we cannot correlate the list
            return false;
        }

        // find the respective node list on the original parent
        var originalList = children;
        switch (originalParent.Kind)
        {
            case Kind.ObjectLiteralExpression:
                originalList = originalParent.PropertyList();
                break;
            case Kind.ArrayLiteralExpression:
                originalList = originalParent.ElementList();
                break;
            case Kind.CallExpression:
            case Kind.NewExpression:
                if (children == parentNode.TypeArgumentList())
                {
                    originalList = originalParent.TypeArgumentList();
                }
                else if (children == parentNode.ArgumentList())
                {
                    originalList = originalParent.ArgumentList();
                }
                break;
            case Kind.Constructor:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
                if (children == parentNode.TypeParameterList())
                {
                    originalList = originalParent.TypeParameterList();
                }
                else if (children == parentNode.ParameterList())
                {
                    originalList = originalParent.ParameterList();
                }
                break;
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                if (children == parentNode.TypeParameterList())
                {
                    originalList = originalParent.TypeParameterList();
                }
                break;
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
                if (children == parentNode.ElementList())
                {
                    originalList = originalParent.ElementList();
                }
                break;
            case Kind.NamedImports:
            case Kind.NamedExports:
                originalList = originalParent.ElementList();
                break;
            case Kind.ImportAttributes:
                originalList = originalParent.AsImportAttributes().Attributes;
                break;
        }

        // if we have the original list, we can use it's result.
        if (originalList != null)
        {
            return originalList.HasTrailingComma();
        }

        return false;
    }

    internal static bool isArrayHole(Node node)
    {
        return AstUtil.IsOmittedExpression(node) || AstUtil.IsBindingElement(node) && node.Name() == null;
    }

    internal void writeDelimiter(ListFormat format)
    {
        switch (format & LFDelimitersMask)
        {
            case LFNone:
                // no delimiter for this format
                break;
            case LFCommaDelimited:
                writePunctuation(",");
                break;
            case LFBarDelimited:
                writeSpace();
                writePunctuation("|");
                break;
            case LFAsteriskDelimited:
                writeSpace();
                writePunctuation("*");
                writeSpace();
                break;
            case LFAmpersandDelimited:
                writeSpace();
                writePunctuation("&");
                break;
        }
    }

    /// <summary>
    /// Emits a list without brackets or raising events.
    /// NOTE: You probably don't want to call this directly and should be using `emitList` instead.
    /// </summary>
    internal void emitListItems(
        Action<Printer, Node> emit,
        Node parentNode,
        ReadOnlySpan<Node> children,
        ListFormat format,
        bool hasTrailingComma,
        TextRange childrenTextRange)
    {
        // Write the opening line terminator or leading whitespace.
        var mayEmitInterveningComments = (format & LFNoInterveningComments) == 0;
        var shouldEmitInterveningComments = mayEmitInterveningComments;

        var leadingLineTerminatorCount = 0;
        if (children.Length > 0)
        {
            leadingLineTerminatorCount = getLeadingLineTerminatorCount(parentNode, children[0], format);
        }
        if (leadingLineTerminatorCount > 0)
        {
            for (var i = 0; i < leadingLineTerminatorCount; i++)
            {
                writeLine();
            }
            shouldEmitInterveningComments = false;
        }
        else if ((format & LFSpaceBetweenBraces) != 0)
        {
            writeSpace();
        }

        // Increase the indent, if requested.
        if ((format & LFIndented) != 0)
        {
            increaseIndent();
        }

        var parentEnd = parentNode != null ? Math.Max(-1, parentNode.End()) : -1; // Go: greatestEnd(-1, parentNode)

        // Emit each child.
        Node previousSibling = null;
        var shouldDecreaseIndentAfterEmit = false;
        foreach (var child in children)
        {
            // Write the delimiter if this is not the first node.
            if ((format & LFAsteriskDelimited) != 0)
            {
                // always write JSDoc in the format "\n *"
                writeLine();
                writeDelimiter(format);
            }
            else if (previousSibling != null)
            {
                // i.e
                //      function commentedParameters(
                //          /* Parameter a */
                //          a
                //          /* End of parameter a */ -> this comment isn't considered to be trailing comment of parameter "a" due to newline
                //          ,
                if ((format & LFDelimitersMask) != 0 && previousSibling.End() != parentEnd)
                {
                    if (!commentsDisabled && shouldEmitTrailingComments(previousSibling))
                    {
                        emitLeadingComments(previousSibling.End(), false /*elided*/);
                    }
                }

                writeDelimiter(format);

                // Write either a line terminator or whitespace to separate the elements.
                var separatingLineTerminatorCount = getSeparatingLineTerminatorCount(previousSibling, child, format);
                if (separatingLineTerminatorCount > 0)
                {
                    // If a synthesized node in a single-line list starts on a new
                    // line, we should increase the indent.
                    if ((format & (LFLinesMask | LFIndented)) == LFSingleLine)
                    {
                        increaseIndent();
                        shouldDecreaseIndentAfterEmit = true;
                    }

                    if (shouldEmitInterveningComments && (format & LFDelimitersMask) != 0 && !AstUtil.PositionIsSynthesized(child.Pos()) && shouldEmitLeadingComments(child))
                    {
                        var commentRange = emitContext.CommentRange(child);
                        emitTrailingCommentsOfPosition(commentRange.Pos, (format & LFSpaceBetweenSiblings) != 0, true /*forceNoNewline*/);
                    }

                    for (var i = 0; i < separatingLineTerminatorCount; i++)
                    {
                        writeLine();
                    }

                    shouldEmitInterveningComments = false;
                }
                else if ((format & LFSpaceBetweenSiblings) != 0)
                {
                    writeSpace();
                }
            }

            // Emit this child.
            if (shouldEmitInterveningComments && shouldEmitLeadingComments(child))
            {
                var commentRange = emitContext.CommentRange(child);
                emitTrailingCommentsOfPosition(commentRange.Pos, false /*prefixSpace*/, false /*forceNoNewline*/);
            }
            else
            {
                shouldEmitInterveningComments = mayEmitInterveningComments;
            }

            nextListElementPos = child.Pos();
            emit(this, child);

            if (shouldDecreaseIndentAfterEmit)
            {
                decreaseIndent();
                shouldDecreaseIndentAfterEmit = false;
            }

            previousSibling = child;
        }

        // Write a trailing comma, if requested.
        var skipTrailingComments = commentsDisabled || !shouldEmitTrailingComments(previousSibling);
        // A trailing hole is only an element if it is followed by a comma.
        var emitTrailingComma = (hasTrailingComma || previousSibling != null && isArrayHole(previousSibling)) && (format & LFAllowTrailingComma) != 0 && (format & LFCommaDelimited) != 0;
        if (emitTrailingComma)
        {
            if (previousSibling != null && !skipTrailingComments)
            {
                emitToken(Kind.CommaToken, previousSibling.End(), WriteKind.Punctuation, previousSibling);
            }
            else
            {
                writePunctuation(",");
            }
        }

        // Emit any trailing comment of the last element in the list
        // i.e
        //       var array = [...
        //          2
        //          /* end of element 2 */
        //       ];
        if (previousSibling != null && parentEnd != previousSibling.End() && (format & LFDelimitersMask) != 0 && !skipTrailingComments)
        {
            int commentsPos;
            if (emitTrailingComma && childrenTextRange.End > 0)
            {
                commentsPos = childrenTextRange.End;
            }
            else
            {
                commentsPos = previousSibling.End();
            }
            emitLeadingComments(commentsPos, false /*elided*/);
        }

        // Decrease the indent, if requested.
        if ((format & LFIndented) != 0)
        {
            decreaseIndent();
        }

        // Write the closing line terminator or closing whitespace.
        var closingLineTerminatorCount = getClosingLineTerminatorCount(parentNode, children.Length > 0 ? children[^1] : null, format, childrenTextRange);
        if (closingLineTerminatorCount > 0)
        {
            for (var i = 0; i < closingLineTerminatorCount; i++)
            {
                writeLine();
            }
        }
        else if ((format & (LFSpaceAfterList | LFSpaceBetweenBraces)) != 0)
        {
            writeSpace();
        }
    }
}
