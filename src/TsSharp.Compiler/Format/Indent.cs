// Ported from TypeScript v7.1.2: tsc/internal/format/indent.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public static partial class FormatUtil
{
    public static int GetIndentationForNode(Node n, TextRange? ignoreActualIndentationRange, SourceFile sourceFile, FormatCodeSettings options)
    {
        var (startline, startpos) = getStartLineAndCharacterForNode(n, sourceFile);
        return getIndentationForNodeWorker(n, startline, startpos, ignoreActualIndentationRange, 0 /*indentationDelta*/, sourceFile, false /*isNextChild*/, options);
    }

    /// <summary>
    /// GetIndentation computes the expected indentation for a position in a source file.
    /// This is the port of SmartIndenter.getIndentation from TypeScript.
    /// </summary>
    public static int GetIndentation(int position, SourceFile sourceFile, FormatCodeSettings options, bool assumeNewLineBeforeCloseBrace)
    {
        if (position > sourceFile.Text().Length)
        {
            return options.BaseIndentSize; // past EOF
        }

        // no indentation when the indent style is set to none,
        // so we can return fast
        if (options.IndentStyle == IndentStyle.None)
        {
            return 0;
        }

        var precedingToken = AstNavUtil.FindPrecedingTokenEx(sourceFile, position, null /*startNode*/, true /*excludeJSDoc*/);

        var enclosingCommentRange = getRangeOfEnclosingComment(sourceFile, position, precedingToken);
        if (enclosingCommentRange is { Kind: Kind.MultiLineCommentTrivia } comment)
        {
            return getCommentIndent(sourceFile, position, options, comment);
        }

        if (precedingToken == null)
        {
            return options.BaseIndentSize;
        }

        // no indentation in string/regex/template literals
        if (isStringOrRegularExpressionOrTemplateLiteral(precedingToken.Kind))
        {
            var tokenStart = ScannerUtil.GetTokenPosOfNode(precedingToken, sourceFile, false);
            if (tokenStart <= position && position < precedingToken.End())
            {
                return 0;
            }
        }

        var lineAtPosition = ScannerUtil.GetECMALineOfPosition(sourceFile, position);

        // indentation is first non-whitespace character in a previous line
        // for block indentation, we should look for a line which contains something that's not
        // whitespace.
        var currentToken = AstNavUtil.GetTokenAtPosition(sourceFile, position);
        // For object literals, we want indentation to work just like with blocks.
        // If the `{` starts in any position (even in the middle of a line), then
        // the following indentation should treat `{` as the start of that line (including leading whitespace).
        // ```
        //     const a: { x: undefined, y: undefined } = {}       // leading 4 whitespaces and { starts in the middle of line
        // ->
        //     const a: { x: undefined, y: undefined } = {
        //         x: undefined,
        //         y: undefined,
        //     }
        // ---------------------
        //     const a: {x : undefined, y: undefined } =
        //      {}
        // ->
        //     const a: { x: undefined, y: undefined } =
        //      {                                                  // leading 5 whitespaces and { starts at 6 column
        //          x: undefined,
        //          y: undefined,
        //      }
        // ```
        var isObjectLiteral = currentToken.Kind == Kind.OpenBraceToken && currentToken.Parent != null && currentToken.Parent.Kind == Kind.ObjectLiteralExpression;
        if (options.IndentStyle == IndentStyle.Block || isObjectLiteral)
        {
            return getBlockIndent(sourceFile, position, options);
        }

        if (precedingToken.Kind == Kind.CommaToken && precedingToken.Parent != null && precedingToken.Parent.Kind != Kind.BinaryExpression)
        {
            // previous token is comma that separates items in list - find the previous item and try to derive indentation from it
            var actualIndentation = getActualIndentationForListItemBeforeComma(precedingToken, sourceFile, options);
            if (actualIndentation != -1)
            {
                return actualIndentation;
            }
        }

        var containerList = getListByPosition(position, precedingToken.Parent, sourceFile);
        // use list position if the preceding token is before any list items
        if (containerList != null && !precedingToken.Loc.ContainedBy(containerList.Loc))
        {
            var useTheSameBaseIndentation = currentToken.Parent != null && currentToken.Parent.Kind is Kind.FunctionExpression or Kind.ArrowFunction;
            var indentSize = useTheSameBaseIndentation ? 0 : options.IndentSize;
            var res = getActualIndentationForListStartLine(containerList, sourceFile, options);
            if (res == -1)
            {
                return indentSize;
            }
            return res + indentSize;
        }

        return getSmartIndent(sourceFile, position, precedingToken, lineAtPosition, assumeNewLineBeforeCloseBrace, options);
    }

    internal static int getCommentIndent(SourceFile sourceFile, int position, FormatCodeSettings options, CommentRange enclosingCommentRange)
    {
        var previousLine = ScannerUtil.GetECMALineOfPosition(sourceFile, position) - 1;
        var commentStartLine = ScannerUtil.GetECMALineOfPosition(sourceFile, enclosingCommentRange.Pos());

        Debug.Assert(commentStartLine >= 0, "commentStartLine >= 0");

        var lineStarts = ScannerUtil.GetECMALineStarts(sourceFile);
        if (previousLine <= commentStartLine)
        {
            return FindFirstNonWhitespaceColumn(lineStarts[commentStartLine], position, sourceFile, options);
        }

        var startPositionOfLine = lineStarts[previousLine];
        var (character, column) = findFirstNonWhitespaceCharacterAndColumn(startPositionOfLine, position, sourceFile, options);

        if (column == 0)
        {
            return column;
        }

        var firstNonWhitespaceCharacterCode = sourceFile.Text()[startPositionOfLine + character];
        if (firstNonWhitespaceCharacterCode == '*')
        {
            return column - 1;
        }
        return column;
    }

    internal static CommentRange? getRangeOfEnclosingComment(SourceFile sourceFile, int position, Node precedingToken)
    {
        var text = sourceFile.Text();
        var tokenAtPosition = AstNavUtil.GetTokenAtPosition(sourceFile, position);
        for (var n = tokenAtPosition; n != null; n = n.Parent)
        {
            if (n.IsJSDoc())
            {
                tokenAtPosition = n.Parent;
                break;
            }
        }
        var tokenStart = AstNavUtil.GetStartOfNode(tokenAtPosition, sourceFile, false /*includeJSDoc*/);
        if (tokenStart <= position && position < tokenAtPosition.End())
        {
            return null;
        }

        // Between two consecutive tokens, all comments are either trailing on the former
        // or leading on the latter (and none are in both lists).
        if (precedingToken != null)
        {
            foreach (var commentRange in ScannerUtil.GetTrailingCommentRanges(null, text, precedingToken.End()))
            {
                if (isInComment(commentRange))
                {
                    return commentRange;
                }
            }
        }
        // Go: getLeadingCommentRangesOfNode
        if (tokenAtPosition.Kind != Kind.JsxText)
        {
            foreach (var commentRange in ScannerUtil.GetLeadingCommentRanges(null, text, tokenAtPosition.Pos()))
            {
                if (isInComment(commentRange))
                {
                    return commentRange;
                }
            }
        }
        return null;

        bool isInComment(in CommentRange commentRange) =>
            commentRange.TextRange.ContainsExclusive(position) ||
            position == commentRange.End() &&
                (commentRange.Kind == Kind.SingleLineCommentTrivia || position == text.Length);
    }

    internal static int getBlockIndent(SourceFile sourceFile, int position, FormatCodeSettings options)
    {
        // move backwards until we find a line with a non-whitespace character,
        // then find the first non-whitespace character for that line.
        // DIVERGENCE: Go moves back by the size in bytes of the character it has read, not of the one before it, so from a
        // no-break space (or any other white space outside ASCII) it lands inside or beyond the previous character, and
        // panics if that is before the start of the text. Here every step is one character, as in the original TypeScript.
        var text = sourceFile.Text();
        var current = position;
        while (current > 0)
        {
            if (current == text.Length || !StringUtil.IsWhiteSpaceLike(text[current]))
            {
                break;
            }
            current--;
        }

        var lineStart = GetLineStartPositionForPosition(current, sourceFile);
        return FindFirstNonWhitespaceColumn(lineStart, current, sourceFile, options);
    }

    internal static int getActualIndentationForListItemBeforeComma(Node commaToken, SourceFile sourceFile, FormatCodeSettings options)
    {
        // previous token is comma that separates items in list - find the previous item and try to derive indentation from it
        if (commaToken.Parent == null)
        {
            return -1;
        }
        var containingList = GetContainingList(commaToken, sourceFile);
        if (containingList == null)
        {
            return -1;
        }
        var commaIndex = Array.IndexOf(containingList.Nodes, commaToken);
        if (commaIndex > 0)
        {
            return deriveActualIndentationFromList(containingList, commaIndex - 1, sourceFile, options);
        }
        return -1;
    }

    internal enum nextTokenKind
    {
        Unknown = 0,
        OpenBrace = 1,
        CloseBrace = 2,
    }

    internal static nextTokenKind nextTokenIsCurlyBraceOnSameLineAsCursor(Node precedingToken, Node current, int lineAtPosition, SourceFile sourceFile)
    {
        var nextToken = AstNavUtil.FindNextToken(precedingToken, current, sourceFile);
        if (nextToken == null)
        {
            return nextTokenKind.Unknown;
        }

        if (nextToken.Kind == Kind.OpenBraceToken)
        {
            // open braces are always indented at the parent level
            return nextTokenKind.OpenBrace;
        }
        else if (nextToken.Kind == Kind.CloseBraceToken)
        {
            // close braces are indented at the parent level if they are located on the same line with cursor
            var nextTokenStartLine = getStartLineForNode(nextToken, sourceFile);
            if (lineAtPosition == nextTokenStartLine)
            {
                return nextTokenKind.CloseBrace;
            }
            return nextTokenKind.Unknown;
        }

        return nextTokenKind.Unknown;
    }

    internal static int getSmartIndent(SourceFile sourceFile, int position, Node precedingToken, int lineAtPosition, bool assumeNewLineBeforeCloseBrace, FormatCodeSettings options)
    {
        // try to find node that can contribute to indentation and includes 'position' starting from 'precedingToken'
        // if such node is found - compute initial indentation for 'position' inside this node
        Node previous = null;
        var current = precedingToken;

        while (current != null)
        {
            if (LsUtilities.PositionBelongsToNode(current, position, sourceFile) && ShouldIndentChildNode(options, current, previous, sourceFile, true))
            {
                var (currentStartLine, currentStartChar) = getStartLineAndCharacterForNode(current, sourceFile);
                var ntk = nextTokenIsCurlyBraceOnSameLineAsCursor(precedingToken, current, lineAtPosition, sourceFile);
                var indentationDelta = 0;
                if (ntk != nextTokenKind.Unknown)
                {
                    // handle cases when codefix is about to be inserted before the close brace
                    if (assumeNewLineBeforeCloseBrace && ntk == nextTokenKind.CloseBrace)
                    {
                        indentationDelta = options.IndentSize;
                    }
                    // else 0
                }
                else
                {
                    if (lineAtPosition != currentStartLine)
                    {
                        indentationDelta = options.IndentSize;
                    }
                }
                return getIndentationForNodeWorker(current, currentStartLine, currentStartChar, null, indentationDelta, sourceFile, true, options);
            }

            // check if current node is a list item - if yes, take indentation from it
            // do not consider parent-child line sharing yet:
            // function foo(a
            //    | preceding node 'a' does share line with its parent but indentation is expected
            var actualIndentation = getActualIndentationForListItem(current, sourceFile, options, true /*listIndentsChild*/);
            if (actualIndentation != -1)
            {
                return actualIndentation;
            }

            previous = current;
            current = current.Parent;
        }
        // no parent was found - return the base indentation of the SourceFile
        return options.BaseIndentSize;
    }

    internal static int getIndentationForNodeWorker(
        Node current,
        int currentStartLine,
        int currentStartCharacter,
        TextRange? ignoreActualIndentationRange,
        int indentationDelta,
        SourceFile sourceFile,
        bool isNextChild,
        FormatCodeSettings options)
    {
        var parent = current.Parent;

        // Walk up the tree and collect indentation for parent-child node pairs. Indentation is not added if
        // * parent and child nodes start on the same line, or
        // * parent is an IfStatement and child starts on the same line as an 'else clause'.
        while (parent != null)
        {
            var useActualIndentation = true;
            if (ignoreActualIndentationRange is { } ignoredRange)
            {
                var start = ScannerUtil.GetTokenPosOfNode(current, sourceFile, false);
                useActualIndentation = start < ignoredRange.Pos || start > ignoredRange.End;
            }

            // The list is needed up to three times below; Go looks it up each time.
            var containerList = GetContainingList(current, sourceFile);
            var (containingListOrParentStartLine, containingListOrParentStartCharacter) = getContainingListOrParentStart(parent, containerList, sourceFile);
            var parentAndChildShareLine = containingListOrParentStartLine == currentStartLine ||
                childStartsOnTheSameLineWithElseInIfStatement(parent, current, currentStartLine, sourceFile);

            if (useActualIndentation)
            {
                // check if current node is a list item - if yes, take indentation from it
                var firstListChild = containerList is { Nodes.Length: > 0 } ? containerList.Nodes[0] : null;
                // A list indents its children if the children begin on a later line than the list itself:
                //
                // f1(               L0 - List start
                //   {               L1 - First child start: indented, along with all other children
                //     prop: 0
                //   },
                //   {
                //     prop: 1
                //   }
                // )
                //
                // f2({             L0 - List start and first child start: children are not indented.
                //   prop: 0             Object properties are indented only one level, because the list
                // }, {                  itself contributes nothing.
                //   prop: 1        L3 - The indentation of the second object literal is best understood by
                // })                    looking at the relationship between the list and *first* list item.
                var listIndentsChild = firstListChild != null && getStartLineForNode(firstListChild, sourceFile) > containingListOrParentStartLine;
                var actualIndentation = getActualIndentationForListItem(current, containerList, sourceFile, options, listIndentsChild);
                if (actualIndentation != -1)
                {
                    return actualIndentation + indentationDelta;
                }

                // try to fetch actual indentation for current node from source text
                actualIndentation = getActualIndentationForNode(current, parent, currentStartLine, currentStartCharacter, parentAndChildShareLine, sourceFile, options);
                if (actualIndentation != -1)
                {
                    return actualIndentation + indentationDelta;
                }
            }

            // increase indentation if parent node wants its content to be indented and parent and child nodes don't start on the same line
            if (ShouldIndentChildNode(options, parent, current, sourceFile, isNextChild) && !parentAndChildShareLine)
            {
                indentationDelta += options.IndentSize;
            }

            // In our AST, a call argument's `parent` is the call-expression, not the argument list.
            // We would like to increase indentation based on the relationship between an argument and its argument-list,
            // so we spoof the starting position of the (parent) call-expression to match the (non-parent) argument-list.
            // But, the spoofed start-value could then cause a problem when comparing the start position of the call-expression
            // to *its* parent (in the case of an iife, an expression statement), adding an extra level of indentation.
            //
            // Instead, when at an argument, we unspoof the starting position of the enclosing call expression
            // *after* applying indentation for the argument.

            var useTrueStart = isArgumentAndStartLineOverlapsExpressionBeingCalled(parent, current, currentStartLine, sourceFile);

            current = parent;
            parent = current.Parent;

            if (useTrueStart)
            {
                (currentStartLine, currentStartCharacter) = getStartLineAndCharacterForNode(current, sourceFile);
            }
            else
            {
                currentStartLine = containingListOrParentStartLine;
                currentStartCharacter = containingListOrParentStartCharacter;
            }
        }

        return indentationDelta + options.BaseIndentSize;
    }

    /// <summary>Function returns -1 if actual indentation for node should not be used (i.e because node is nested expression)</summary>
    internal static int getActualIndentationForNode(Node current, Node parent, int currentLine, int currentChar, bool parentAndChildShareLine, SourceFile sourceFile, FormatCodeSettings options)
    {
        // actual indentation is used for statements\declarations if one of cases below is true:
        // - parent is SourceFile - by default immediate children of SourceFile are not indented except when user indents them manually
        // - parent and child are not on the same line
        var useActualIndentation = (AstUtil.IsDeclaration(current) || AstUtil.IsStatementButNotDeclaration(current)) && (parent.Kind == Kind.SourceFile || !parentAndChildShareLine);

        if (!useActualIndentation)
        {
            return -1;
        }

        return findColumnForFirstNonWhitespaceCharacterInLine(currentLine, currentChar, sourceFile, options);
    }

    internal static bool isArgumentAndStartLineOverlapsExpressionBeingCalled(Node parent, Node child, int childStartLine, SourceFile sourceFile)
    {
        if (!(AstUtil.IsCallExpression(parent) && ((ReadOnlySpan<Node>)parent.Arguments()).Contains(child)))
        {
            return false;
        }
        var expressionOfCallExpressionEnd = parent.Expression().End();
        var expressionOfCallExpressionEndLine = ScannerUtil.GetECMALineOfPosition(sourceFile, expressionOfCallExpressionEnd);
        return expressionOfCallExpressionEndLine == childStartLine;
    }

    internal static int getActualIndentationForListItem(Node node, SourceFile sourceFile, FormatCodeSettings options, bool listIndentsChild) =>
        getActualIndentationForListItem(node, GetContainingList(node, sourceFile), sourceFile, options, listIndentsChild);

    private static int getActualIndentationForListItem(Node node, NodeList containingList, SourceFile sourceFile, FormatCodeSettings options, bool listIndentsChild)
    {
        if (node.Parent != null && node.Parent.Kind == Kind.VariableDeclarationList)
        {
            // VariableDeclarationList has no wrapping tokens
            return -1;
        }
        if (containingList != null)
        {
            var index = Array.IndexOf(containingList.Nodes, node);
            if (index != -1)
            {
                var result = deriveActualIndentationFromList(containingList, index, sourceFile, options);
                if (result != -1)
                {
                    return result;
                }
            }
            var delta = listIndentsChild ? options.IndentSize : 0;
            var res = getActualIndentationForListStartLine(containingList, sourceFile, options);
            if (res == -1)
            {
                return delta;
            }
            return res + delta;
        }
        return -1;
    }

    internal static int getActualIndentationForListStartLine(NodeList list, SourceFile sourceFile, FormatCodeSettings options)
    {
        if (list == null)
        {
            return -1;
        }
        var (line, @char) = ScannerUtil.GetECMALineAndByteOffsetOfPosition(sourceFile, list.Loc.Pos);
        return findColumnForFirstNonWhitespaceCharacterInLine(line, @char, sourceFile, options);
    }

    internal static int deriveActualIndentationFromList(NodeList list, int index, SourceFile sourceFile, FormatCodeSettings options)
    {
        Debug.Assert(list != null && index >= 0 && index < list.Nodes.Length);

        var node = list.Nodes[index];

        // walk toward the start of the list starting from current node and check if the line is the same for all items.
        // if end line for item [i - 1] differs from the start line for item [i] - find column of the first non-whitespace character on the line of item [i]

        var (line, @char) = getStartLineAndCharacterForNode(node, sourceFile);

        for (var i = index; i >= 0; i--)
        {
            if (list.Nodes[i].Kind == Kind.CommaToken)
            {
                continue;
            }
            // skip list items that ends on the same line with the current list element
            var prevEndLine = ScannerUtil.GetECMALineOfPosition(sourceFile, list.Nodes[i].End());
            if (prevEndLine != line)
            {
                return findColumnForFirstNonWhitespaceCharacterInLine(line, @char, sourceFile, options);
            }

            (line, @char) = getStartLineAndCharacterForNode(list.Nodes[i], sourceFile);
        }
        return -1;
    }

    internal static int findColumnForFirstNonWhitespaceCharacterInLine(int line, int @char, SourceFile sourceFile, FormatCodeSettings options)
    {
        var lineStart = ScannerUtil.GetECMALineStarts(sourceFile)[line];
        return FindFirstNonWhitespaceColumn(lineStart, lineStart + @char, sourceFile, options);
    }

    public static int FindFirstNonWhitespaceColumn(int startPos, int endPos, SourceFile sourceFile, FormatCodeSettings options) =>
        findFirstNonWhitespaceCharacterAndColumn(startPos, endPos, sourceFile, options).Column;

    /// <summary>
    /// Character is the actual index of the character since the beginning of the line.
    /// Column - position of the character after expanding tabs to spaces.
    /// "0\t2$"
    /// value of 'character' for '$' is 3
    /// value of 'column' for '$' is 6 (assuming that tab size is 4)
    /// </summary>
    internal static (int Character, int Column) findFirstNonWhitespaceCharacterAndColumn(int startPos, int endPos, SourceFile sourceFile, FormatCodeSettings options)
    {
        var column = 0;
        var text = sourceFile.Text();
        var pos = startPos;
        // UTF16: all white space characters are single UTF-16 units.
        while (pos < endPos)
        {
            var ch = text[pos];
            if (!StringUtil.IsWhiteSpaceSingleLine(ch))
            {
                break;
            }

            if (ch == '\t')
            {
                if (options.TabSize > 0)
                {
                    column += options.TabSize - (column % options.TabSize);
                }
            }
            else
            {
                column++;
            }

            pos++;
        }
        return (pos - startPos, column);
    }

    internal static bool childStartsOnTheSameLineWithElseInIfStatement(Node parent, Node child, int childStartLine, SourceFile sourceFile)
    {
        if (parent.Kind == Kind.IfStatement && parent.AsIfStatement().ElseStatement == child)
        {
            var elseKeyword = AstNavUtil.FindPrecedingTokenEx(sourceFile, child.Pos(), parent, false /*excludeJSDoc*/);
            Debug.Assert(elseKeyword != null);
            var elseKeywordStartLine = getStartLineForNode(elseKeyword, sourceFile);
            return elseKeywordStartLine == childStartLine;
        }
        return false;
    }

    internal static (int Line, int Character) getStartLineAndCharacterForNode(Node n, SourceFile sourceFile) =>
        ScannerUtil.GetECMALineAndByteOffsetOfPosition(sourceFile, ScannerUtil.GetTokenPosOfNode(n, sourceFile, false));

    internal static int getStartLineForNode(Node n, SourceFile sourceFile) =>
        ScannerUtil.GetECMALineOfPosition(sourceFile, ScannerUtil.GetTokenPosOfNode(n, sourceFile, false));

    public static NodeList GetContainingList(Node node, SourceFile sourceFile)
    {
        if (node.Parent == null)
        {
            return null;
        }
        return getListByRange(ScannerUtil.GetTokenPosOfNode(node, sourceFile, false), node.End(), node.Parent, sourceFile);
    }

    internal static NodeList getListByPosition(int pos, Node node, SourceFile sourceFile)
    {
        if (node == null)
        {
            return null;
        }
        return getListByRange(pos, pos, node, sourceFile);
    }

    internal static NodeList getListByRange(int start, int end, Node node, SourceFile sourceFile)
    {
        var r = new TextRange(start, end);
        switch (node.Kind)
        {
            case Kind.TypeReference:
                return getList(node.TypeArgumentList(), r, sourceFile);
            case Kind.ObjectLiteralExpression:
                return getList(node.PropertyList(), r, sourceFile);
            case Kind.ArrayLiteralExpression:
                return getList(node.ElementList(), r, sourceFile);
            case Kind.TypeLiteral:
                return getList(node.MemberList(), r, sourceFile);
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.Constructor:
            case Kind.ConstructorType:
            case Kind.ConstructSignature:
                return getList(node.TypeParameterList(), r, sourceFile) ?? getList(node.ParameterList(), r, sourceFile);
            case Kind.GetAccessor:
                return getList(node.ParameterList(), r, sourceFile);
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSDocTemplateTag:
                return getList(node.TypeParameterList(), r, sourceFile);
            case Kind.NewExpression:
            case Kind.CallExpression:
                return getList(node.TypeArgumentList(), r, sourceFile) ?? getList(node.ArgumentList(), r, sourceFile);
            case Kind.VariableDeclarationList:
                return getList(node.AsVariableDeclarationList().Declarations, r, sourceFile);
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
            case Kind.NamedImports:
            case Kind.NamedExports:
                return getList(node.ElementList(), r, sourceFile);
        }
        return null; // TODO: should this be a panic? It isn't in strada.
    }

    internal static NodeList getList(NodeList list, TextRange r, SourceFile sourceFile)
    {
        if (list == null)
        {
            return null;
        }
        if (r.ContainedBy(getVisualListRange(list.Loc, sourceFile)))
        {
            return list;
        }
        return null;
    }

    internal static TextRange getVisualListRange(TextRange list, SourceFile sourceFile)
    {
        // In strada, this relied on the services .getChildren method, which manifested synthetic token nodes
        // _however_, the logic boils down to "find the child with the matching span and adjust its start to the
        // previous (possibly token) child's end and its end to the token start of the following element" - basically
        // expanding the range to encompass all the neighboring non-token trivia
        // Now, we perform that logic with the scanner instead
        var prior = AstNavUtil.FindPrecedingToken(sourceFile, list.Pos);
        var priorEnd = prior == null ? list.Pos : prior.End();
        // Find the token that starts at or after list.End() using the scanner
        var scan = ScannerUtil.GetScannerForSourceFile(sourceFile, list.End);
        var nextStart = scan.Token() == Kind.EndOfFile ? list.End : scan.TokenStart();
        return new TextRange(priorEnd, nextStart);
    }

    private static (int Line, int Character) getContainingListOrParentStart(Node parent, NodeList containingList, SourceFile sourceFile)
    {
        var startPos = containingList != null ? containingList.Loc.Pos : ScannerUtil.GetTokenPosOfNode(parent, sourceFile, false);
        return ScannerUtil.GetECMALineAndByteOffsetOfPosition(sourceFile, startPos);
    }

    internal static bool isControlFlowEndingStatement(Kind kind, Kind parentKind)
    {
        switch (kind)
        {
            case Kind.ReturnStatement:
            case Kind.ThrowStatement:
            case Kind.ContinueStatement:
            case Kind.BreakStatement:
                return parentKind != Kind.Block;
            default:
                return false;
        }
    }

    /// <summary>True when the parent node should indent the given child by an explicit rule.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="parent">The parent.</param>
    /// <param name="child">The child, or null.</param>
    /// <param name="sourceFile">The file, or null to ignore rules that depend on its lines.</param>
    /// <param name="isNextChild">If true, we are judging indent of a hypothetical child *after* this one, not the current child.</param>
    public static bool ShouldIndentChildNode(FormatCodeSettings settings, Node parent, Node child, SourceFile sourceFile, bool isNextChild = false) =>
        NodeWillIndentChild(settings, parent, child, sourceFile, false) && !(isNextChild && child != null && isControlFlowEndingStatement(child.Kind, parent.Kind));

    public static bool NodeWillIndentChild(FormatCodeSettings settings, Node parent, Node child, SourceFile sourceFile, bool indentByDefault)
    {
        var childKind = child != null ? child.Kind : Kind.Unknown;

        switch (parent.Kind)
        {
            case Kind.ExpressionStatement:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.ArrayLiteralExpression:
            case Kind.Block:
            case Kind.ModuleBlock:
            case Kind.ObjectLiteralExpression:
            case Kind.TypeLiteral:
            case Kind.MappedType:
            case Kind.TupleType:
            case Kind.ParenthesizedExpression:
            case Kind.PropertyAccessExpression:
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.VariableStatement:
            case Kind.ExportAssignment:
            case Kind.ReturnStatement:
            case Kind.ConditionalExpression:
            case Kind.ArrayBindingPattern:
            case Kind.ObjectBindingPattern:
            case Kind.JsxOpeningElement:
            case Kind.JsxOpeningFragment:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxExpression:
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.Parameter:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.ParenthesizedType:
            case Kind.TaggedTemplateExpression:
            case Kind.AwaitExpression:
            case Kind.NamedExports:
            case Kind.NamedImports:
            case Kind.ExportSpecifier:
            case Kind.ImportSpecifier:
            case Kind.PropertyDeclaration:
            case Kind.CaseClause:
            case Kind.DefaultClause:
                return true;
            case Kind.CaseBlock:
                return settings.IndentSwitchCase.IsTrueOrUnknown();
            case Kind.VariableDeclaration:
            case Kind.PropertyAssignment:
            case Kind.BinaryExpression:
                if (settings.IndentMultiLineObjectLiteralBeginningOnBlankLine.IsFalseOrUnknown() && sourceFile != null && childKind == Kind.ObjectLiteralExpression)
                {
                    return rangeIsOnOneLine(child.Loc, sourceFile);
                }
                if (parent.Kind == Kind.BinaryExpression && sourceFile != null && childKind == Kind.JsxElement)
                {
                    var parentStartLine = ScannerUtil.GetECMALineOfPosition(sourceFile, ScannerUtil.SkipTrivia(sourceFile.Text(), parent.Pos()));
                    var childStartLine = ScannerUtil.GetECMALineOfPosition(sourceFile, ScannerUtil.SkipTrivia(sourceFile.Text(), child.Pos()));
                    return parentStartLine != childStartLine;
                }
                if (parent.Kind != Kind.BinaryExpression)
                {
                    return true;
                }
                return indentByDefault;
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.ForStatement:
            case Kind.IfStatement:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return childKind != Kind.Block;
            case Kind.ArrowFunction:
                if (sourceFile != null && childKind == Kind.ParenthesizedExpression)
                {
                    return rangeIsOnOneLine(child.Loc, sourceFile);
                }
                return childKind != Kind.Block;
            case Kind.ExportDeclaration:
                return childKind != Kind.NamedExports;
            case Kind.ImportDeclaration:
                return childKind != Kind.ImportClause || (child.AsImportClause().NamedBindings != null && child.AsImportClause().NamedBindings.Kind != Kind.NamedImports);
            case Kind.JsxElement:
                return childKind != Kind.JsxClosingElement;
            case Kind.JsxFragment:
                return childKind != Kind.JsxClosingFragment;
            case Kind.IntersectionType:
            case Kind.UnionType:
            case Kind.SatisfiesExpression:
                if (childKind is Kind.TypeLiteral or Kind.TupleType or Kind.MappedType)
                {
                    return false;
                }
                return indentByDefault;
            case Kind.TryStatement:
                if (childKind == Kind.Block)
                {
                    return false;
                }
                return indentByDefault;
        }

        // No explicit rule for given nodes so the result will follow the default value argument
        return indentByDefault;
    }

    // A multiline conditional typically increases the indentation of its whenTrue and whenFalse children:
    //
    // condition
    //
    //	? whenTrue
    //	: whenFalse;
    //
    // However, that indentation does not apply if the subexpressions themselves span multiple lines,
    // applying their own indentation:
    //
    //	(() => {
    //	  return complexCalculationForCondition();
    //	})() ? {
    //
    //	  whenTrue: 'multiline object literal'
    //	} : (
    //
    //	whenFalse('multiline parenthesized expression')
    //
    // );
    //
    // In these cases, we must discard the indentation increase that would otherwise be applied to the
    // whenTrue and whenFalse children to avoid double-indenting their contents. To identify this scenario,
    // we check for the whenTrue branch beginning on the line that the condition ends, and the whenFalse
    // branch beginning on the line that the whenTrue branch ends.
    internal static bool childIsUnindentedBranchOfConditionalExpression(Node parent, Node child, int childStartLine, SourceFile sourceFile)
    {
        if (parent.Kind != Kind.ConditionalExpression)
        {
            return false;
        }
        var conditional = parent.AsConditionalExpression();
        if (child == conditional.WhenTrue || child == conditional.WhenFalse)
        {
            var conditionEndLine = ScannerUtil.GetECMALineOfPosition(sourceFile, conditional.Condition.End());
            if (child == conditional.WhenTrue)
            {
                return childStartLine == conditionEndLine;
            }
            else
            {
                // On the whenFalse side, we have to look at the whenTrue side, because if that one was
                // indented, whenFalse must also be indented:
                //
                // const y = true
                //   ? 1 : (          L1: whenTrue indented because it's on a new line
                //     0              L2: indented two stops, one because whenTrue was indented
                //   );                   and one because of the parentheses spanning multiple lines
                var trueStartLine = getStartLineForNode(conditional.WhenTrue, sourceFile);
                var trueEndLine = ScannerUtil.GetECMALineOfPosition(sourceFile, conditional.WhenTrue.End());
                return conditionEndLine == trueStartLine && trueEndLine == childStartLine;
            }
        }
        return false;
    }

    internal static bool argumentStartsOnSameLineAsPreviousArgument(Node parent, Node child, int childStartLine, SourceFile sourceFile)
    {
        if (AstUtil.IsCallExpression(parent) || AstUtil.IsNewExpression(parent))
        {
            // If it's not one of the arguments, don't look past this. Can't look at previous node if first.
            var arguments = (ReadOnlySpan<Node>)parent.Arguments();
            var currentIndex = arguments.IndexOf(child);
            if (currentIndex > 0)
            {
                return childStartLine == ScannerUtil.GetECMALineOfPosition(sourceFile, arguments[currentIndex - 1].End());
            }
        }
        return false;
    }
}
