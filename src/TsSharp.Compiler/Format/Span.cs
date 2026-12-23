// Ported from TypeScript v7.1.2: tsc/internal/format/span.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public static partial class FormatUtil
{
    /// <summary>The closure of Go's findEnclosingNode: the first child that contains the range.</summary>
    private ref struct EnclosingChildFinder(TextRange range, SourceFile sourceFile) : INodeVisitor
    {
        internal Node candidate;

        public bool Visit(Node c)
        {
            // The range test on the full node saves looking for the start of most tokens.
            if ((c.Flags & NodeFlags.Reparsed) == 0 && range.ContainedBy(c.Loc) && range.ContainedBy(withTokenStart(c, sourceFile)))
            {
                candidate = c;
                return true;
            }
            return false;
        }

        public readonly bool VisitList(NodeList list) => throw new NotSupportedException();
    }

    /// <summary>find node that fully contains given text range</summary>
    internal static Node findEnclosingNode(TextRange r, SourceFile sourceFile)
    {
        var n = sourceFile.AsNode();
        while (true)
        {
            var finder = new EnclosingChildFinder(r, sourceFile);
            n.ForEachChild(ref finder);
            if (finder.candidate == null)
            {
                return n;
            }
            n = finder.candidate;
        }
    }

    /// <summary>
    /// Start of the original range might fall inside the comment - scanner will not yield appropriate results
    /// This function will look for token that is located before the start of target range
    /// and return its end as start position for the scanner.
    /// </summary>
    internal static int getScanStartPosition(Node enclosingNode, TextRange originalRange, SourceFile sourceFile)
    {
        var adjusted = withTokenStart(enclosingNode, sourceFile);
        var start = adjusted.Pos;
        if (start == originalRange.Pos && enclosingNode.End() == originalRange.End)
        {
            return start;
        }

        // exclude JSDoc so the scan never starts inside a JSDoc comment
        var precedingToken = AstNavUtil.FindPrecedingTokenEx(sourceFile, originalRange.Pos, null /*startNode*/, true /*excludeJSDoc*/);
        if (precedingToken == null)
        {
            // no preceding token found - start from the beginning of enclosing node
            return enclosingNode.Pos();
        }

        // preceding token ends after the start of original range (i.e when originalRange.pos falls in the middle of literal)
        // start from the beginning of enclosingNode to handle the entire 'originalRange'
        if (precedingToken.End() >= originalRange.Pos)
        {
            return enclosingNode.Pos();
        }

        return precedingToken.End();
    }

    /// <summary>
    /// For cases like
    /// <code>
    /// if (a ||
    ///     b ||$
    ///     c) {...}
    /// </code>
    /// If we hit Enter at $ we want line '    b ||' to be indented.
    /// Formatting will be applied to the last two lines.
    /// Node that fully encloses these lines is binary expression 'a ||...'.
    /// Initial indentation for this node will be 0.
    /// Binary expressions don't introduce new indentation scopes, however it is possible
    /// that some parent node on the same line does - like if statement in this case.
    /// Note that we are considering parents only from the same line with initial node -
    /// if parent is on the different line - its delta was already contributed
    /// to the initial indentation.
    /// </summary>
    internal static int getOwnOrInheritedDelta(Node n, FormatCodeSettings options, SourceFile sourceFile)
    {
        var previousLine = -1;
        Node child = null;
        while (n != null)
        {
            var line = getStartLineForNode(n, sourceFile);
            if (previousLine != -1 && line != previousLine)
            {
                break;
            }

            if (ShouldIndentChildNode(options, n, child, sourceFile))
            {
                return options.IndentSize;
            }

            previousLine = line;
            child = n;
            n = n.Parent;
        }
        return 0;
    }

    internal static int getNonDecoratorTokenPosOfNode(Node node, SourceFile file)
    {
        file ??= AstUtil.GetSourceFileOfNode(node);
        if (AstUtil.HasDecorators(node))
        {
            var modifiers = node.ModifierNodes();
            for (var i = modifiers.Length - 1; i >= 0; i--)
            {
                if (AstUtil.IsDecorator(modifiers[i]))
                {
                    return ScannerUtil.SkipTrivia(file.Text(), modifiers[i].End());
                }
            }
        }
        return ScannerUtil.GetTokenPosOfNode(node, file, false);
    }

    internal static bool isStringOrRegularExpressionOrTemplateLiteral(Kind kind) =>
        kind == Kind.StringLiteral || kind == Kind.RegularExpressionLiteral || AstUtil.IsTemplateLiteralKind(kind);

    internal static bool isComment(Kind kind) => kind is Kind.SingleLineCommentTrivia or Kind.MultiLineCommentTrivia;

    // Go relies on the cache of repeated spaces and tabs inside strings.Repeat; string has none, so the short ones are kept here.
    private static readonly string[] s_spaces = new string[65];

    private static string spaces(int count) =>
        (uint)count < (uint)s_spaces.Length ? s_spaces[count] ??= new string(' ', count) : new string(' ', count);

    /// <summary>
    /// The number of tabs and of spaces after them that make up an indentation. Deciding whether a line has the right
    /// indentation already needs no string; one is made only for an edit.
    /// </summary>
    internal static (int Tabs, int Spaces) getIndentationParts(int indentation, FormatCodeSettings options)
    {
        if (options.ConvertTabsToSpaces.IsTrue())
        {
            return (0, indentation);
        }
        if (options.TabSize == 0)
        {
            return (0, 0);
        }
        // Go: math.Floor of the quotient. It differs from integer division for negative values only, and then both throw.
        var tabs = indentation < 0 ? -1 : indentation / options.TabSize;
        return (tabs, indentation - (tabs * options.TabSize));
    }

    internal static string getIndentationString(int indentation, FormatCodeSettings options)
    {
        var (tabs, spaceCount) = getIndentationParts(indentation, options);
        if (tabs == 0)
        {
            return spaces(spaceCount);
        }
        var result = new string('\t', tabs);
        return spaceCount > 0 ? result + spaces(spaceCount) : result;
    }

    internal static Kind getFirstNonDecoratorTokenOfNode(Node node)
    {
        if (AstUtil.CanHaveModifiers(node))
        {
            // The first modifier after the first decorator; callers have checked that there is a decorator.
            var afterDecorator = false;
            foreach (var modifier in (ReadOnlySpan<Node>)node.ModifierNodes())
            {
                afterDecorator |= AstUtil.IsDecorator(modifier);
                if (afterDecorator && AstUtil.IsModifier(modifier))
                {
                    return modifier.Kind;
                }
            }
        }

        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
                return Kind.ClassKeyword;
            case Kind.InterfaceDeclaration:
                return Kind.InterfaceKeyword;
            case Kind.FunctionDeclaration:
                return Kind.FunctionKeyword;
            case Kind.EnumDeclaration:
                return Kind.EnumKeyword;
            case Kind.GetAccessor:
                return Kind.GetKeyword;
            case Kind.SetAccessor:
                return Kind.SetKeyword;
            case Kind.MethodDeclaration:
                if (node.AsMethodDeclaration().AsteriskToken != null)
                {
                    return Kind.AsteriskToken;
                }
                goto case Kind.PropertyDeclaration;

            case Kind.PropertyDeclaration:
            case Kind.Parameter:
                var name = AstUtil.GetNameOfDeclaration(node);
                if (name != null)
                {
                    return name.Kind;
                }
                break;
        }

        return Kind.Unknown;
    }
}

/// <summary>
/// The syntax errors inside the formatted range (Go: the closure made by <c>prepareRangeContainsErrorFunction</c>). The
/// default value has no errors.
/// </summary>
internal struct RangeErrors
{
    private readonly TextRange[] _sorted;
    private int _index;

    internal RangeErrors(Diagnostic[] errors, TextRange originalRange)
    {
        // pick only errors that fall in range
        List<TextRange> sorted = null;
        foreach (var error in (ReadOnlySpan<Diagnostic>)errors)
        {
            if (originalRange.Overlaps(error.Loc()))
            {
                (sorted ??= []).Add(error.Loc());
            }
        }
        if (sorted != null)
        {
            _sorted = [.. sorted];
            GoSort.SortStableFunc(_sorted, static (a, b) => a.Pos - b.Pos);
        }
    }

    internal bool Contains(TextRange r)
    {
        if (_sorted == null)
        {
            return false;
        }

        // in current implementation sequence of arguments [r1, r2...] is monotonically increasing.
        // 'index' tracks the index of the most recent error that was checked.
        while (true)
        {
            if (_index >= _sorted.Length)
            {
                // all errors in the range were already checked -> no error in specified range
                return false;
            }

            var err = _sorted[_index];

            if (r.End <= err.Pos)
            {
                // specified range ends before the error referred by 'index' - no error in range
                return false;
            }

            if (r.Overlaps(err))
            {
                // specified range overlaps with error range
                return true;
            }

            _index++;
        }
    }
}

internal enum LineAction : byte
{
    None,
    LineAdded,
    LineRemoved,
}

/// <summary>
/// The indentation scope of one node. Go allocates one per node and passes a pointer; here it lives in the stack frame of
/// the node's <see cref="FormatSpanWorker.processNode"/> and is passed by reference.
/// </summary>
internal struct DynamicIndenter(Node node, int nodeStartLine, int indentation, int delta, FormatCodeSettings options, SourceFile sourceFile)
{
    private readonly Node node = node;
    private readonly int nodeStartLine = nodeStartLine;
    private int indentation = indentation;
    private int delta = delta;

    private readonly FormatCodeSettings options = options;
    private readonly SourceFile sourceFile = sourceFile;

    internal readonly int getIndentationForComment(Kind kind, int tokenIndentation, Node container)
    {
        switch (kind)
        {
            // preceding comment to the token that closes the indentation scope inherits the indentation from the scope
            // ..  {
            //     // comment
            // }
            case Kind.CloseBraceToken:
            case Kind.CloseBracketToken:
            case Kind.CloseParenToken:
                return indentation + getDelta(container);
        }
        if (tokenIndentation != -1)
        {
            return tokenIndentation;
        }
        return indentation;
    }

    // if list end token is LessThanToken '>' then its delta should be explicitly suppressed
    // so that LessThanToken as a binary operator can still be indented.
    // foo.then
    //
    //	<
    //	    number,
    //	    string,
    //	>();
    //
    // vs
    // var a = xValue
    //
    //	> yValue;
    internal readonly int getIndentationForToken(int line, Kind kind, Node container, bool suppressDelta)
    {
        if (!suppressDelta && shouldAddDelta(line, kind, container))
        {
            return indentation + getDelta(container);
        }
        return indentation;
    }

    internal readonly int getIndentation() => indentation;

    internal readonly int getDelta(Node child)
    {
        // Delta value should be zero when the node explicitly prevents indentation of the child node
        if (FormatUtil.NodeWillIndentChild(options, node, child, sourceFile, true))
        {
            return delta;
        }
        return 0;
    }

    internal void recomputeIndentation(bool lineAdded, Node parent)
    {
        if (FormatUtil.ShouldIndentChildNode(options, parent, node, sourceFile))
        {
            if (lineAdded)
            {
                indentation += options.IndentSize;
            }
            else
            {
                indentation -= options.IndentSize;
            }
            delta = FormatUtil.ShouldIndentChildNode(options, node, null, null) ? options.IndentSize : 0;
        }
    }

    private readonly bool shouldAddDelta(int line, Kind kind, Node container)
    {
        switch (kind)
        {
            // open and close brace, 'else' and 'while' (in do statement) tokens has indentation of the parent
            case Kind.OpenBraceToken:
            case Kind.CloseBraceToken:
            case Kind.CloseParenToken:
            case Kind.ElseKeyword:
            case Kind.WhileKeyword:
            case Kind.AtToken:
                return false;
            case Kind.SlashToken:
            case Kind.GreaterThanToken:
                switch (container.Kind)
                {
                    case Kind.JsxOpeningElement:
                    case Kind.JsxClosingElement:
                    case Kind.JsxSelfClosingElement:
                        return false;
                }
                break;
            case Kind.OpenBracketToken:
            case Kind.CloseBracketToken:
                if (container.Kind != Kind.MappedType)
                {
                    return false;
                }
                break;
        }
        // if token line equals to the line of containing node (this is a first token in the node) - use node indentation
        return nodeStartLine != line &&
            // if this token is the first token following the list of decorators, we do not need to indent
            !(AstUtil.HasDecorators(node) && kind == FormatUtil.getFirstNonDecoratorTokenOfNode(node));
    }
}

/// <summary>Go: <c>formatSpanWorker</c>.</summary>
internal sealed class FormatSpanWorker(
    FormatCodeSettings options,
    string newLine,
    TextRange originalRange,
    Node enclosingNode,
    int initialIndentation,
    int delta,
    FormatRequestKind requestKind,
    RangeErrors rangeErrors,
    SourceFile sourceFile)
{
    private readonly string text = sourceFile.Text();
    private readonly int[] lineStarts = ScannerUtil.GetECMALineStarts(sourceFile);
    private readonly FormattingContext formattingContext = FormattingContext.NewFormattingContext(sourceFile, requestKind, options);
    private RangeErrors rangeErrors = rangeErrors;

    private FormattingScanner formattingScanner;

    private readonly List<TextChange> edits = [];
    private TextRangeWithKind previousRange;
    private int previousRangeTriviaEnd;
    private Node previousParent;
    private int previousRangeStartLine;

    private Node childContextNode;
    private int lastIndentedLine = -1;
    private int indentationOnLastIndentedLine = -1;

    // PERF: the line found last. Tokens come in order, so the next position is nearly always on that line or the next one.
    private int lineHint;

    // PERF: the token start found last. A node and its first children start at the same position.
    private int knownPos = -1;
    private int knownTokenStart;

    /// <summary>Go: <c>scanner.GetECMALineOfPosition</c>.</summary>
    private int getLineOfPosition(int pos)
    {
        var starts = lineStarts;
        var line = lineHint;
        if (pos >= starts[line])
        {
            if (line + 1 == starts.Length || pos < starts[line + 1])
            {
                return line;
            }
            if (line + 2 == starts.Length || pos < starts[line + 2])
            {
                return lineHint = line + 1;
            }
        }
        return lineHint = ScannerUtil.ComputeLineOfPosition(starts, pos);
    }

    /// <summary>
    /// Go: <c>scanner.GetECMAEndLinePosition</c>, the position of the last character of a line without its line break.
    /// Go scans the line from its start; the start of the next line tells the same.
    /// </summary>
    private int getEndLinePosition(int line)
    {
        if (line + 1 == lineStarts.Length)
        {
            return text.Length - 1;
        }
        var lineBreak = lineStarts[line + 1] - 1;
        if (text[lineBreak] == '\n' && lineBreak > lineStarts[line] && text[lineBreak - 1] == '\r')
        {
            lineBreak--;
        }
        return lineBreak - 1;
    }

    /// <summary>Go: <c>scanner.GetTokenPosOfNode(node, sourceFile, false)</c>.</summary>
    private int getTokenPosOfNode(Node node)
    {
        var loc = node.Loc;
        // These cases do not skip plain trivia (see ScannerUtil.GetTokenPosOfNode).
        if (loc.Len == 0 || node.Kind == Kind.JsxText || (node.Flags & NodeFlags.JSDoc) != 0 || AstUtil.IsJSDocNode(node))
        {
            return ScannerUtil.GetTokenPosOfNode(node, sourceFile, false);
        }
        if (loc.Pos != knownPos)
        {
            knownTokenStart = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false);
            knownPos = loc.Pos;
        }
        return knownTokenStart;
    }

    /// <summary>Go tests <c>previousRange != NewTextRangeWithKind(0, 0, 0)</c>.</summary>
    private bool hasPreviousRange => previousRange != default;

    internal List<TextChange> execute(FormattingScanner s)
    {
        formattingScanner = s;
        formattingScanner.advance();

        if (formattingScanner.isOnToken())
        {
            var tokenStart = getTokenPosOfNode(enclosingNode);
            var startLine = getLineOfPosition(tokenStart);
            var undecoratedStartLine = startLine;
            if (AstUtil.HasDecorators(enclosingNode))
            {
                undecoratedStartLine = getLineOfPosition(FormatUtil.getNonDecoratorTokenPosOfNode(enclosingNode, sourceFile));
            }

            processNode(enclosingNode, tokenStart, enclosingNode, startLine, undecoratedStartLine, initialIndentation, delta);
        }

        // Leading trivia items get attached to and processed with the token that proceeds them. If the
        // range ends in the middle of some leading trivia, the token that proceeds them won't be in the
        // range and thus won't get processed. So we process those remaining trivia items here.
        var remainingTrivia = formattingScanner.LeadingTrivia;
        if (remainingTrivia.Length > 0)
        {
            var indentation = initialIndentation;
            if (FormatUtil.NodeWillIndentChild(options, enclosingNode, null, sourceFile, false))
            {
                indentation += options.IndentSize;
            }

            indentTriviaItems(remainingTrivia, indentation, true, isRemainingTrivia: true);

            if (options.TrimTrailingWhitespace.IsTrue())
            {
                trimTrailingWhitespacesForRemainingRange(remainingTrivia);
            }
        }

        if (hasPreviousRange && formattingScanner.getTokenFullStart() >= originalRange.End)
        {
            // Formatting edits happen by looking at pairs of contiguous tokens (see `processPair`),
            // typically inserting or deleting whitespace between them. The recursive `processNode`
            // logic above bails out as soon as it encounters a token that is beyond the end of the
            // range we're supposed to format (or if we reach the end of the file). But this potentially
            // leaves out an edit that would occur *inside* the requested range but cannot be discovered
            // without looking at one token *beyond* the end of the range: consider the line `x = { }`
            // with a selection from the beginning of the line to the space inside the curly braces,
            // inclusive. We would expect a format-selection would delete the space (if rules apply),
            // but in order to do that, we need to process the pair ["{", "}"], but we stopped processing
            // just before getting there. This block handles this trailing edit.
            TextRangeWithKind tokenInfo = default;
            if (formattingScanner.isOnEOF())
            {
                tokenInfo = formattingScanner.readEOFTokenRange();
            }
            else if (formattingScanner.isOnToken())
            {
                tokenInfo = formattingScanner.readTokenInfo(enclosingNode);
            }

            if (tokenInfo.Loc.Pos == previousRangeTriviaEnd)
            {
                // We need to check that tokenInfo and previousRange are contiguous: the `originalRange`
                // may have ended in the middle of a token, which means we will have stopped formatting
                // on that token, leaving `previousRange` pointing to the token before it, but already
                // having moved the formatting scanner (where we just got `tokenInfo`) to the next token.
                // If this happens, our supposed pair [previousRange, tokenInfo] actually straddles the
                // token that intersects the end of the range we're supposed to format, so the pair will
                // produce bogus edits if we try to `processPair`. Recall that the point of this logic is
                // to perform a trailing edit at the end of the selection range: but there can be no valid
                // edit in the middle of a token where the range ended, so if we have a non-contiguous
                // pair here, we're already done and we can ignore it.
                var parent = AstNavUtil.FindPrecedingToken(sourceFile, tokenInfo.Loc.End)?.Parent ?? previousParent;
                var line = getLineOfPosition(tokenInfo.Loc.Pos);
                processPair(
                    tokenInfo,
                    line,
                    parent,
                    previousRange,
                    previousRangeStartLine,
                    previousParent,
                    parent,
                    ref Unsafe.NullRef<DynamicIndenter>());
            }
        }

        return edits;
    }

    /// <summary>
    /// Visits the children of one node (Go: a NodeVisitor with a VisitNodes hook, and four fields of the worker that are
    /// saved and restored around each node). Lists arrive as a whole, modifiers and single children one by one.
    /// </summary>
    private ref struct ChildVisitor : INodeVisitor
    {
        internal FormatSpanWorker worker;
        internal Node node;
        internal ref DynamicIndenter indenter;
        internal int nodeStartLine;
        internal int undecoratedNodeStartLine;

        public static bool InterceptsLists => true;

        public readonly bool Visit(Node child)
        {
            worker.processChildNode(node, child, -1, ref indenter, undecoratedNodeStartLine, false, false);
            return false;
        }

        public readonly bool VisitList(NodeList list)
        {
            worker.processChildNodes(node, list, nodeStartLine, ref indenter);
            return false;
        }
    }

    /// <summary>
    /// Go has more parameters (<c>indenter</c>, <c>nodeStartLine</c>, <c>undecoratedNodeStartLine</c>, <c>parentStartLine</c>
    /// for items outside a list): they are not read, or only for list items. <c>node</c> and <c>parent</c> are always the same.
    /// </summary>
    private int processChildNode(
        Node parent,
        Node child,
        int inheritedIndentation,
        ref DynamicIndenter parentDynamicIndentation,
        int undecoratedParentStartLine,
        bool isListItem,
        bool isFirstListItem)
    {
        var childLoc = child.Loc;
        Debug.Assert(!AstUtil.NodeIsSynthesized(child));

        if (AstUtil.NodeIsMissing(child) || (child.Flags & NodeFlags.Reparsed) != 0)
        {
            return inheritedIndentation;
        }
        var childStartPos = getTokenPosOfNode(child);
        var childStartLine = getLineOfPosition(childStartPos);

        var isErrorMemberListElement = (child.Flags & NodeFlags.ThisNodeHasError) != 0 && FormatUtil.isMemberListElement(parent, child);
        // if child is a list item - try to get its indentation, only if parent is within the original range.
        var childIndentationAmount = -1;

        if (!isErrorMemberListElement && isListItem && parent.Loc.ContainedBy(originalRange))
        {
            childIndentationAmount = tryComputeIndentationForListItem(childStartPos, childLoc.End, undecoratedParentStartLine, originalRange, inheritedIndentation);
            if (childIndentationAmount != -1)
            {
                inheritedIndentation = childIndentationAmount;
            }
        }

        // child node is outside the target range - do not dive inside
        if (!originalRange.Overlaps(childLoc))
        {
            if (childLoc.End < originalRange.Pos)
            {
                formattingScanner.skipToEndOf(childLoc);
            }
            return inheritedIndentation;
        }

        if (childLoc.Len == 0)
        {
            return inheritedIndentation;
        }

        while (formattingScanner.isOnToken() && formattingScanner.getTokenFullStart() < originalRange.End)
        {
            // proceed any parent tokens that are located prior to child.getStart()
            var token = formattingScanner.readTokenInfo(parent);
            if (token.Loc.End > originalRange.End)
            {
                return inheritedIndentation;
            }
            if (token.Loc.End > childStartPos)
            {
                if (token.Loc.Pos > childStartPos)
                {
                    formattingScanner.skipToStartOf(childLoc);
                }
                // stop when formatting scanner advances past the beginning of the child
                break;
            }

            consumeTokenAndAdvanceScanner(token, parent, ref parentDynamicIndentation, parent, false);
        }

        if (!formattingScanner.isOnToken() || formattingScanner.getTokenFullStart() >= originalRange.End)
        {
            return inheritedIndentation;
        }

        if (AstUtil.IsTokenKind(child.Kind))
        {
            // if child node is a token, it does not impact indentation, proceed it using parent indentation scope rules
            var token = formattingScanner.readTokenInfo(child);
            // JSX text shouldn't affect indenting
            if (child.Kind != Kind.JsxText)
            {
                Debug.Assert(token.Loc.End == childLoc.End, "Token end is child end");
                consumeTokenAndAdvanceScanner(token, parent, ref parentDynamicIndentation, child, false);
                return inheritedIndentation;
            }
        }

        var effectiveParentStartLine = child.Kind == Kind.Decorator ? childStartLine : undecoratedParentStartLine;
        int childIndentation;
        var delta = 0;
        if (isErrorMemberListElement)
        {
            childIndentation = getCurrentIndentationAtPosition(childStartPos);
        }
        else
        {
            (childIndentation, delta) = computeIndentation(child, childStartLine, childIndentationAmount, parent, ref parentDynamicIndentation, effectiveParentStartLine);
        }

        var undecoratedChildStartLine = childStartLine;
        if (AstUtil.HasDecorators(child))
        {
            undecoratedChildStartLine = getLineOfPosition(FormatUtil.getNonDecoratorTokenPosOfNode(child, sourceFile));
        }

        processNode(child, childStartPos, childContextNode, childStartLine, undecoratedChildStartLine, childIndentation, delta);

        childContextNode = parent;

        if (isFirstListItem && parent.Kind == Kind.ArrayLiteralExpression && inheritedIndentation == -1)
        {
            inheritedIndentation = childIndentation;
        }

        return inheritedIndentation;
    }

    private void processChildNodes(Node parent, NodeList nodes, int parentStartLine, ref DynamicIndenter parentDynamicIndentation)
    {
        Debug.Assert(!AstUtil.PositionIsSynthesized(nodes.Pos()));
        Debug.Assert(!AstUtil.PositionIsSynthesized(nodes.End()));

        var listStartToken = FormatUtil.getOpenTokenForList(parent, nodes);

        DynamicIndenter ownIndentation;
        scoped ref var listDynamicIndentation = ref parentDynamicIndentation;
        var startLine = parentStartLine;

        // node range is outside the target range - do not dive inside
        if (!originalRange.Overlaps(nodes.Loc))
        {
            if (nodes.End() < originalRange.Pos && (nodes.Nodes.Length == 0 || (nodes.Nodes[0].Flags & NodeFlags.Reparsed) == 0))
            {
                formattingScanner.skipToEndOf(nodes.Loc);
            }
            return;
        }

        if (listStartToken != Kind.Unknown)
        {
            // introduce a new indentation scope for lists (including list start and end tokens)
            while (formattingScanner.isOnToken() && formattingScanner.getTokenFullStart() < originalRange.End)
            {
                var token = formattingScanner.readTokenInfo(parent);
                if (token.Loc.End > nodes.Pos())
                {
                    // stop when formatting scanner moves past the beginning of node list
                    break;
                }
                else if (token.Kind == listStartToken)
                {
                    // consume list start token
                    startLine = getLineOfPosition(token.Loc.Pos);

                    consumeTokenAndAdvanceScanner(token, parent, ref parentDynamicIndentation, parent, false);

                    int indentationOnListStartToken;
                    if (indentationOnLastIndentedLine != -1)
                    {
                        // scanner just processed list start token so consider last indentation as list indentation
                        // function foo(): { // last indentation was 0, list item will be indented based on this value
                        //   foo: number;
                        // }: {};
                        indentationOnListStartToken = indentationOnLastIndentedLine;
                    }
                    else
                    {
                        indentationOnListStartToken = getCurrentIndentationAtPosition(token.Loc.Pos);
                    }

                    ownIndentation = new DynamicIndenter(parent, parentStartLine, indentationOnListStartToken, options.IndentSize, options, sourceFile);
                    listDynamicIndentation = ref ownIndentation;
                }
                else
                {
                    // consume any tokens that precede the list as child elements of 'node' using its indentation scope
                    consumeTokenAndAdvanceScanner(token, parent, ref parentDynamicIndentation, parent, false);
                }
            }
        }

        var inheritedIndentation = -1;
        for (var i = 0; i < nodes.Nodes.Length; i++)
        {
            inheritedIndentation = processChildNode(parent, nodes.Nodes[i], inheritedIndentation, ref listDynamicIndentation, startLine, true, i == 0);
        }

        var listEndToken = FormatUtil.getCloseTokenForOpenToken(listStartToken);
        if (listEndToken != Kind.Unknown && formattingScanner.isOnToken() && formattingScanner.getTokenFullStart() < originalRange.End)
        {
            var token = formattingScanner.readTokenInfo(parent);
            if (token.Kind == Kind.CommaToken)
            {
                // consume the comma
                consumeTokenAndAdvanceScanner(token, parent, ref listDynamicIndentation, parent, false);
                if (formattingScanner.isOnToken())
                {
                    token = formattingScanner.readTokenInfo(parent);
                }
                else
                {
                    return;
                }
            }

            // consume the list end token only if it is still belong to the parent
            // there might be the case when current token matches end token but does not considered as one
            // function (x: function) <--
            // without this check close paren will be interpreted as list end token for function expression which is wrong
            if (token.Kind == listEndToken && token.Loc.ContainedBy(parent.Loc))
            {
                // consume list end token
                consumeTokenAndAdvanceScanner(token, parent, ref listDynamicIndentation, parent, true /*isListEndToken*/);
            }
        }
    }

    private int getCurrentIndentationAtPosition(int pos) =>
        FormatUtil.FindFirstNonWhitespaceColumn(lineStarts[getLineOfPosition(pos)], pos, sourceFile, options);

    private (int Indentation, int Delta) computeIndentation(Node node, int startLine, int inheritedIndentation, Node parent, ref DynamicIndenter parentDynamicIndentation, int effectiveParentStartLine)
    {
        var delta = 0;
        if (FormatUtil.ShouldIndentChildNode(options, node, null, null))
        {
            delta = options.IndentSize;
        }

        if (effectiveParentStartLine == startLine)
        {
            // if node is located on the same line with the parent
            // - inherit indentation from the parent
            // - push children if either parent of node itself has non-zero delta
            var indentation = startLine == lastIndentedLine ? indentationOnLastIndentedLine : parentDynamicIndentation.getIndentation();
            return (indentation, Math.Min(options.IndentSize, parentDynamicIndentation.getDelta(node) + delta));
        }
        else if (inheritedIndentation == -1)
        {
            if (node.Kind == Kind.OpenParenToken && startLine == lastIndentedLine)
            {
                // the is used for chaining methods formatting
                // - we need to get the indentation on last line and the delta of parent
                return (indentationOnLastIndentedLine, parentDynamicIndentation.getDelta(node));
            }
            else if (FormatUtil.childStartsOnTheSameLineWithElseInIfStatement(parent, node, startLine, sourceFile) ||
                FormatUtil.childIsUnindentedBranchOfConditionalExpression(parent, node, startLine, sourceFile) ||
                FormatUtil.argumentStartsOnSameLineAsPreviousArgument(parent, node, startLine, sourceFile))
            {
                return (parentDynamicIndentation.getIndentation(), delta);
            }
            else
            {
                var i = parentDynamicIndentation.getIndentation();
                if (i == -1)
                {
                    return (i, delta);
                }
                return (i + parentDynamicIndentation.getDelta(node), delta);
            }
        }

        return (inheritedIndentation, delta);
    }

    /// <summary>
    /// Tries to compute the indentation for a list element.
    /// If list element is not in range then
    /// function will pick its actual indentation
    /// so it can be pushed downstream as inherited indentation.
    /// If list element is in the range - its indentation will be equal
    /// to inherited indentation from its predecessors.
    /// </summary>
    private int tryComputeIndentationForListItem(int startPos, int endPos, int parentStartLine, TextRange r, int inheritedIndentation)
    {
        var r2 = new TextRange(startPos, endPos);
        if (r.Overlaps(r2) || r2.ContainedBy(r)) /* Not to miss zero-range nodes e.g. JsxText */
        {
            if (inheritedIndentation != -1)
            {
                return inheritedIndentation;
            }
        }
        else
        {
            var startLine = getLineOfPosition(startPos);
            var column = getCurrentIndentationAtPosition(startPos);
            if (startLine != parentStartLine || startPos == column)
            {
                // Use the base indent size if it is greater than
                // the indentation of the inherited predecessor.
                return Math.Max(options.BaseIndentSize, column);
            }
        }
        return -1;
    }

    private void processNode(Node node, int nodeStartPos, Node contextNode, int nodeStartLine, int undecoratedNodeStartLine, int indentation, int delta)
    {
        if (!originalRange.Overlaps(new TextRange(nodeStartPos, node.End())))
        {
            return;
        }

        var nodeDynamicIndentation = new DynamicIndenter(node, nodeStartLine, indentation, delta, options, sourceFile);

        // a useful observations when tracking context node
        //        /
        //      [a]
        //   /   |   \
        //  [b] [c] [d]
        // node 'a' is a context node for nodes 'b', 'c', 'd'
        // except for the leftmost leaf token in [b] - in this case context node ('e') is located somewhere above 'a'
        // this rule can be applied recursively to child nodes of 'a'.
        //
        // context node is set to parent node value after processing every child node
        // context node is set to parent of the token after processing every token

        childContextNode = contextNode;

        // if there are any tokens that logically belong to node and interleave child nodes
        // such tokens will be consumed in processChildNode for the child that follows them
        var visitor = new ChildVisitor
        {
            worker = this,
            node = node,
            indenter = ref nodeDynamicIndentation,
            nodeStartLine = nodeStartLine,
            undecoratedNodeStartLine = undecoratedNodeStartLine,
        };
        node.ForEachChild(ref visitor);

        // proceed any tokens in the node that are located after child nodes
        var end = Math.Min(node.End(), originalRange.End);
        while (formattingScanner.isOnToken() && formattingScanner.getTokenFullStart() < originalRange.End)
        {
            var token = formattingScanner.readTokenInfo(node);
            if (token.Loc.End > end)
            {
                break;
            }
            consumeTokenAndAdvanceScanner(token, node, ref nodeDynamicIndentation, node, false);
        }
    }

    private LineAction processPair(
        in TextRangeWithKind currentItem,
        int currentStartLine,
        Node currentParent,
        in TextRangeWithKind previousItem,
        int previousStartLine,
        Node previousParent,
        Node contextNode,
        ref DynamicIndenter dynamicIndentation)
    {
        formattingContext.UpdateContext(previousItem, previousStartLine, previousParent, currentItem, currentStartLine, currentParent, contextNode);

        Span<byte> currentRules = stackalloc byte[RulesMap.MaxAppliedRules];
        currentRules = currentRules[..RulesMap.getRules(formattingContext, currentRules)];

        var trimTrailingWhitespaces = !options.TrimTrailingWhitespace.IsFalse();
        var lineAction = LineAction.None;

        if (currentRules.Length > 0)
        {
            // Apply rules in reverse order so that higher priority rules (which are first in the array)
            // win in a conflict with lower priority rules.
            for (var i = currentRules.Length - 1; i >= 0; i--)
            {
                ref readonly var rule = ref RulesMap.Rules[currentRules[i]];
                lineAction = applyRuleEdits(rule, previousItem, previousStartLine, currentItem, currentStartLine);
                // LineRemoved: Handle the case where the next line is moved to be the end of this line.
                // In this case we don't indent the next line in the next pass.
                // LineAdded: Handle the case where token2 is moved to the new line.
                // In this case we indent token2 in the next pass but we set
                // sameLineIndent flag to notify the indenter that the indentation is within the line.
                if (lineAction != LineAction.None && !Unsafe.IsNullRef(ref dynamicIndentation) &&
                    getTokenPosOfNode(currentParent) == currentItem.Loc.Pos)
                {
                    dynamicIndentation.recomputeIndentation(lineAction == LineAction.LineAdded /*lineAddedByFormatting*/, contextNode);
                }

                // We need to trim trailing whitespace between the tokens if they were on different lines, and no rule was applied to put them on the same line
                trimTrailingWhitespaces = trimTrailingWhitespaces && (rule.Action & RuleAction.DeleteSpace) == 0 && rule.Flags != RuleFlags.CanDeleteNewLines;
            }
        }
        else
        {
            trimTrailingWhitespaces = trimTrailingWhitespaces && currentItem.Kind != Kind.EndOfFile;
        }

        if (currentStartLine != previousStartLine && trimTrailingWhitespaces)
        {
            // We need to trim trailing whitespace between the tokens if they were on different lines, and no rule was applied to put them on the same line
            trimTrailingWhitespacesForLines(previousStartLine, currentStartLine, previousItem);
        }

        return lineAction;
    }

    private LineAction applyRuleEdits(in Rule rule, in TextRangeWithKind previousRange, int previousStartLine, in TextRangeWithKind currentRange, int currentStartLine)
    {
        var onLaterLine = currentStartLine != previousStartLine;
        switch (rule.Action)
        {
            case RuleAction.StopProcessingSpaceActions:
                // no action required
                return LineAction.None;
            case RuleAction.DeleteSpace:
                if (previousRange.Loc.End != currentRange.Loc.Pos)
                {
                    // delete characters starting from t1.end up to t2.pos exclusive
                    recordDelete(previousRange.Loc.End, currentRange.Loc.Pos - previousRange.Loc.End);
                    return onLaterLine ? LineAction.LineRemoved : LineAction.None;
                }
                break;
            case RuleAction.DeleteToken:
                recordDelete(previousRange.Loc.Pos, previousRange.Loc.Len);
                break;
            case RuleAction.InsertNewLine:
                // exit early if we on different lines and rule cannot change number of newlines
                // if line1 and line2 are on subsequent lines then no edits are required - ok to exit
                // if line1 and line2 are separated with more than one newline - ok to exit since we cannot delete extra new lines
                if (rule.Flags != RuleFlags.CanDeleteNewLines && previousStartLine != currentStartLine)
                {
                    return LineAction.None;
                }

                // edit should not be applied if we have one line feed between elements
                var lineDelta = currentStartLine - previousStartLine;
                if (lineDelta != 1)
                {
                    recordReplace(previousRange.Loc.End, currentRange.Loc.Pos - previousRange.Loc.End, newLine);
                    return onLaterLine ? LineAction.None : LineAction.LineAdded;
                }
                break;
            case RuleAction.InsertSpace:
                // exit early if we on different lines and rule cannot change number of newlines
                if (rule.Flags != RuleFlags.CanDeleteNewLines && previousStartLine != currentStartLine)
                {
                    return LineAction.None;
                }

                var posDelta = currentRange.Loc.Pos - previousRange.Loc.End;
                if (posDelta != 1 || text[previousRange.Loc.End] != ' ')
                {
                    recordReplace(previousRange.Loc.End, posDelta, " ");
                    return onLaterLine ? LineAction.LineRemoved : LineAction.None;
                }
                break;
            case RuleAction.InsertTrailingSemicolon:
                recordReplace(previousRange.Loc.End, 0, ";");
                break;
        }
        return LineAction.None;
    }

    private LineAction processRange(in TextRangeWithKind r, int rangeStartLine, Node parent, Node contextNode, ref DynamicIndenter dynamicIndentation)
    {
        var rangeHasError = rangeErrors.Contains(r.Loc);
        var lineAction = LineAction.None;
        if (!rangeHasError)
        {
            if (!hasPreviousRange)
            {
                // trim whitespaces starting from the beginning of the span up to the current line
                var originalStartLine = getLineOfPosition(originalRange.Pos);
                trimTrailingWhitespacesForLines(originalStartLine, rangeStartLine, default);
            }
            else
            {
                lineAction = processPair(r, rangeStartLine, parent, previousRange, previousRangeStartLine, previousParent, contextNode, ref dynamicIndentation);
            }
        }

        previousRange = r;
        previousRangeTriviaEnd = r.Loc.End;
        previousParent = parent;
        previousRangeStartLine = rangeStartLine;

        return lineAction;
    }

    private void processTrivia(ReadOnlySpan<TextRangeWithKind> trivia, Node parent, Node contextNode, ref DynamicIndenter dynamicIndentation)
    {
        foreach (ref readonly var triviaItem in trivia)
        {
            if (FormatUtil.isComment(triviaItem.Kind) && triviaItem.Loc.ContainedBy(originalRange))
            {
                processRange(triviaItem, getLineOfPosition(triviaItem.Loc.Pos), parent, contextNode, ref dynamicIndentation);
            }
        }
    }

    /// <summary>
    /// Trimming will be done for lines after the previous range.
    /// Exclude comments as they had been previously processed.
    /// </summary>
    private void trimTrailingWhitespacesForRemainingRange(ReadOnlySpan<TextRangeWithKind> trivias)
    {
        var startPos = hasPreviousRange ? previousRange.Loc.End : originalRange.Pos;

        foreach (ref readonly var trivia in trivias)
        {
            if (FormatUtil.isComment(trivia.Kind))
            {
                if (startPos < trivia.Loc.Pos)
                {
                    trimTrailingWitespacesForPositions(startPos, trivia.Loc.Pos - 1, previousRange);
                }

                // UTF16: Go continues one byte after the comment. If a multi-byte character follows (a no-break space, or
                // the line break U+2028), that is still inside this character and on the line of the comment.
                var end = trivia.Loc.End;
                startPos = end < text.Length && text[end] >= 0x80 ? end : end + 1;
            }
        }

        if (startPos < originalRange.End)
        {
            trimTrailingWitespacesForPositions(startPos, originalRange.End, previousRange);
        }
    }

    private void trimTrailingWitespacesForPositions(int startPos, int endPos, in TextRangeWithKind previousRange)
    {
        var startLine = getLineOfPosition(startPos);
        var endLine = getLineOfPosition(endPos);

        trimTrailingWhitespacesForLines(startLine, endLine + 1, previousRange);
    }

    private void trimTrailingWhitespacesForLines(int line1, int line2, in TextRangeWithKind r)
    {
        for (var line = line1; line < line2; line++)
        {
            var lineStartPosition = lineStarts[line];
            var lineEndPosition = getEndLinePosition(line);

            // do not trim whitespaces in comments or template expression
            if (r != default && (FormatUtil.isComment(r.Kind) || FormatUtil.isStringOrRegularExpressionOrTemplateLiteral(r.Kind)) && r.Loc.Pos <= lineEndPosition && r.Loc.End > lineEndPosition)
            {
                continue;
            }

            // UTF16: Go (getTrailingWhitespaceStartPosition) goes back byte by byte and decodes at each byte. The last byte
            // of a multi-byte character decodes to an invalid rune, which is no white space, so trimming stops at a
            // no-break space and the like: only ASCII white space is removed.
            var whitespaceStart = lineEndPosition + 1;
            while (whitespaceStart > lineStartPosition && FormatUtil.isTrimmedWhiteSpace(text[whitespaceStart - 1]))
            {
                whitespaceStart--;
            }
            recordDelete(whitespaceStart, lineEndPosition + 1 - whitespaceStart);
        }
    }

    private void insertIndentation(int pos, int indentation, bool lineAdded)
    {
        if (lineAdded)
        {
            // new line is added before the token by the formatting rules
            // insert indentation string at the very beginning of the token
            recordReplace(pos, 0, FormatUtil.getIndentationString(indentation, options));
        }
        else
        {
            var startLinePosition = lineStarts[getLineOfPosition(pos)];
            var beforeToken = text.AsSpan(startLinePosition, pos - startLinePosition);
            if (indentation != characterToColumn(beforeToken) || indentationIsDifferent(indentation, startLinePosition))
            {
                recordReplace(startLinePosition, beforeToken.Length, FormatUtil.getIndentationString(indentation, options));
            }
        }
    }

    // UTF16: Go counts one column per byte, so its column is larger if there is a multi-byte character before the token.
    // The caller finds a difference either way, because such text is not the indentation string.
    private int characterToColumn(ReadOnlySpan<char> textBeforeCharacter)
    {
        var tabSize = options.TabSize;
        var column = 0;
        foreach (var ch in textBeforeCharacter)
        {
            if (ch == '\t')
            {
                if (tabSize > 0)
                {
                    column += tabSize - (column % tabSize);
                }
            }
            else
            {
                column++;
            }
        }
        return column;
    }

    private bool indentationIsDifferent(int indentation, int startLinePosition)
    {
        var (tabs, spaces) = FormatUtil.getIndentationParts(indentation, options);
        var length = tabs + spaces;
        if (startLinePosition + length > text.Length)
        {
            return true;
        }
        var actual = text.AsSpan(startLinePosition, length);
        return actual[..tabs].ContainsAnyExcept('\t') || actual[tabs..].ContainsAnyExcept(' ');
    }

    /// <summary>
    /// Go's last parameter is a function to indent a single-line comment. There are two of them: one for the trivia before a
    /// token, and one for the trivia at the end of the range, whose comments no token has processed.
    /// </summary>
    private bool indentTriviaItems(ReadOnlySpan<TextRangeWithKind> trivia, int commentIndentation, bool indentNextTokenOrTrivia, bool isRemainingTrivia)
    {
        foreach (ref readonly var triviaItem in trivia)
        {
            var triviaInRange = triviaItem.Loc.ContainedBy(originalRange);
            switch (triviaItem.Kind)
            {
                case Kind.MultiLineCommentTrivia:
                    if (triviaInRange)
                    {
                        indentMultilineComment(triviaItem.Loc, commentIndentation, !indentNextTokenOrTrivia);
                    }
                    indentNextTokenOrTrivia = false;
                    break;
                case Kind.SingleLineCommentTrivia:
                    if (indentNextTokenOrTrivia && triviaInRange)
                    {
                        if (isRemainingTrivia)
                        {
                            processRange(triviaItem, getLineOfPosition(triviaItem.Loc.Pos), enclosingNode, enclosingNode, ref Unsafe.NullRef<DynamicIndenter>());
                        }
                        insertIndentation(triviaItem.Loc.Pos, commentIndentation, false);
                    }
                    indentNextTokenOrTrivia = false;
                    break;
                case Kind.NewLineTrivia:
                    indentNextTokenOrTrivia = true;
                    break;
            }
        }
        return indentNextTokenOrTrivia;
    }

    private void indentMultilineComment(TextRange commentRange, int indentation, bool firstLineIsIndented)
    {
        // split comment in lines
        var startLine = getLineOfPosition(commentRange.Pos);
        var endLine = getLineOfPosition(commentRange.End);

        if (startLine == endLine)
        {
            if (!firstLineIsIndented)
            {
                // treat as single line comment
                insertIndentation(commentRange.Pos, indentation, false);
            }
            return;
        }

        // Go collects the parts of the comment, one per line, in a slice; the line starts give the same ranges.
        var (firstCharacter, firstColumn) = FormatUtil.findFirstNonWhitespaceCharacterAndColumn(lineStarts[startLine], commentRange.Pos, sourceFile, options);

        // shift all parts on the delta size
        var delta = indentation - firstColumn;
        for (var line = firstLineIsIndented ? startLine + 1 : startLine; line <= endLine; line++)
        {
            var startLinePos = lineStarts[line];
            var nonWhitespaceCharacter = firstCharacter;
            var nonWhitespaceColumn = firstColumn;
            if (line != startLine)
            {
                var end = commentRange.End;
                if (line != endLine)
                {
                    // The end of a part is the position of the last character of its line, not the position after it.
                    // UTF16: Go's position is that of the last byte, so a multi-byte character still belongs to the part.
                    end = getEndLinePosition(line);
                    if (end >= startLinePos && text[end] >= 0x80)
                    {
                        end++;
                    }
                }
                (nonWhitespaceCharacter, nonWhitespaceColumn) = FormatUtil.findFirstNonWhitespaceCharacterAndColumn(startLinePos, end, sourceFile, options);
            }
            var newIndentation = nonWhitespaceColumn + delta;
            if (newIndentation > 0)
            {
                recordReplace(startLinePos, nonWhitespaceCharacter, FormatUtil.getIndentationString(newIndentation, options));
            }
            else
            {
                recordDelete(startLinePos, nonWhitespaceCharacter);
            }
        }
    }

    private void recordDelete(int start, int length)
    {
        if (length != 0)
        {
            edits.Add(new TextChange(new TextRange(start, start + length), ""));
        }
    }

    private void recordReplace(int start, int length, string newText)
    {
        if (length != 0 || newText.Length != 0)
        {
            edits.Add(new TextChange(new TextRange(start, start + length), newText));
        }
    }

    private void consumeTokenAndAdvanceScanner(TextRangeWithKind token, Node parent, ref DynamicIndenter dynamicIndentation, Node container, bool isListEndToken)
    {
        // The trivia of the token the scanner has read last; both stay valid until advance().
        var leadingTrivia = formattingScanner.LeadingTrivia;
        var trailingTrivia = formattingScanner.TrailingTrivia;

        var lastTriviaWasNewLine = formattingScanner.lastTrailingTriviaWasNewLine();
        var indentToken = false;

        if (leadingTrivia.Length > 0)
        {
            processTrivia(leadingTrivia, parent, childContextNode, ref dynamicIndentation);
        }

        var lineAction = LineAction.None;
        var isTokenInRange = token.Loc.ContainedBy(originalRange);

        var tokenStartLine = getLineOfPosition(token.Loc.Pos);

        if (isTokenInRange)
        {
            var rangeHasError = rangeErrors.Contains(token.Loc);
            // save previousRange since processRange will overwrite this value with current one
            var savePreviousRange = previousRange;
            lineAction = processRange(token, tokenStartLine, parent, childContextNode, ref dynamicIndentation);
            // do not indent comments\token if token range overlaps with some error
            if (!rangeHasError)
            {
                if (lineAction == LineAction.None)
                {
                    // indent token only if end line of previous range does not match start line of the token
                    // When there's no previous range (first token), TS sets prevEndLine to undefined.
                    // tokenStart.line !== undefined is always true in JS, so indentToken = lastTriviaWasNewLine.
                    indentToken = lastTriviaWasNewLine &&
                        (savePreviousRange == default || tokenStartLine != getLineOfPosition(savePreviousRange.Loc.End));
                }
                else
                {
                    indentToken = lineAction == LineAction.LineAdded;
                }
            }
        }

        if (trailingTrivia.Length > 0)
        {
            previousRangeTriviaEnd = trailingTrivia[^1].Loc.End;
            // If any trailing comment trivia extends past the original range, it won't be
            // processed by processTrivia (which skips comments not contained by originalRange).
            // Cap previousRangeTriviaEnd before such comments so the trailing edit contiguity
            // check in execute() won't pair across unprocessed comment content.
            foreach (ref readonly var trivia in trailingTrivia)
            {
                if (FormatUtil.isComment(trivia.Kind) && !trivia.Loc.ContainedBy(originalRange))
                {
                    previousRangeTriviaEnd = trivia.Loc.Pos;
                    break;
                }
            }
            processTrivia(trailingTrivia, parent, childContextNode, ref dynamicIndentation);
        }

        if (indentToken)
        {
            var tokenIndentation = -1;
            if (isTokenInRange && !rangeErrors.Contains(token.Loc))
            {
                tokenIndentation = dynamicIndentation.getIndentationForToken(tokenStartLine, token.Kind, container, isListEndToken);
            }
            var indentNextTokenOrTrivia = true;
            if (leadingTrivia.Length > 0)
            {
                var commentIndentation = dynamicIndentation.getIndentationForComment(token.Kind, tokenIndentation, container);
                indentNextTokenOrTrivia = indentTriviaItems(leadingTrivia, commentIndentation, indentNextTokenOrTrivia, isRemainingTrivia: false);
            }

            // indent token only if is it is in target range and does not overlap with any error ranges
            if (tokenIndentation != -1 && indentNextTokenOrTrivia)
            {
                insertIndentation(token.Loc.Pos, tokenIndentation, lineAction == LineAction.LineAdded);

                lastIndentedLine = tokenStartLine;
                indentationOnLastIndentedLine = tokenIndentation;
            }
        }

        formattingScanner.advance();

        childContextNode = parent;
    }
}
