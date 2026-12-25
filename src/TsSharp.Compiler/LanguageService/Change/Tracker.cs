// Ported from TypeScript v7.1.2: tsc/internal/ls/change/tracker.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.Formatting.FormatUtil;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices.Change;

public readonly record struct NodeOptions
{
    /// <summary>Text to be inserted before the new node</summary>
    public string Prefix { get => field ?? ""; init; }

    /// <summary>Text to be inserted after the new node</summary>
    public string Suffix { get => field ?? ""; init; }

    /// <summary>Text of inserted node will be formatted with this indentation, otherwise indentation will be inferred from the old node</summary>
    internal int? indentation { get; init; }

    /// <summary>Text of inserted node will be formatted with this delta, otherwise delta will be inferred from the new node kind</summary>
    internal int? delta { get; init; }

    public LeadingTriviaOption LeadingTriviaOption { get; init; }
    public TrailingTriviaOption TrailingTriviaOption { get; init; }
    internal string joiner { get => field ?? ""; init; }
}

public enum LeadingTriviaOption
{
    None = 0,
    Exclude = 1,
    IncludeAll = 2,
    JSDoc = 3,
    StartLine = 4,
}

public enum TrailingTriviaOption
{
    None = 0,
    Exclude = 1,
    ExcludeWhitespace = 2,
    Include = 3,
}

/// <summary>
/// Collects changes to source files, in terms of nodes or text, and turns them into LSP text edits. New nodes are made
/// with <see cref="NodeFactory"/>.
/// </summary>
public sealed partial class Tracker
{
    private enum trackerEditKind
    {
        Text = 1,
        Remove = 2,
        ReplaceWithSingleNode = 3,
        ReplaceWithMultipleNodes = 4,
    }

    private sealed class trackerEdit
    {
        public trackerEditKind kind;
        public TextRange TextRange;
        public string NewText = ""; // kind == text
        public Node Node; // single
        public Node[] nodes; // multiple
        public NodeOptions options;
    }

    // initialized with
    private readonly FormatCodeSettings formatSettings;
    private readonly string newLine;
    private readonly Converters converters;
    private readonly Context ctx;

    /// <summary>Go embeds the emit context and the factory, so that <c>t.NewIdentifier</c> is <c>t.NodeFactory.NewIdentifier</c> here.</summary>
    public readonly EmitContext EmitContext;
    public readonly NodeFactory NodeFactory;

    // DIVERGENCE: Go iterates over the three maps below in random order; here it is the order of insertion.
    private readonly MultiMap<SourceFile, trackerEdit> changes = new();
    private readonly List<(SourceFile sourceFile, Node node)> deletedNodes = [];
    private readonly Dictionary<Node, SourceFile> nodesWithInsertionsAtStart = [];

    /// <summary>
    /// unmappableFiles collects the files for which an edit could not be represented within a single
    /// verbatim span of the original text. GetChanges drops their edits so a partial, corrupting change is
    /// never emitted for a content-mapped file.
    /// </summary>
    private readonly HashSet<RootedFilePath> unmappableFiles = [];

    public Tracker(Context ctx, CompilerOptions compilerOptions, FormatCodeSettings formatOptions, Converters converters)
    {
        EmitContext = PrinterUtil.NewEmitContext();
        NodeFactory = EmitContext.Factory.AsNodeFactory();
        newLine = compilerOptions.NewLine.GetNewLineCharacter();
        this.ctx = WithFormatCodeSettings(ctx, formatOptions, newLine); // !!! formatSettings in context?
        this.converters = converters;
        formatSettings = formatOptions;
    }

    /// <summary>
    /// GetChanges returns the accumulated text edits grouped by file name. Any file whose edits could not be
    /// faithfully mapped back onto content-mapped original text is omitted from the returned map, and its name
    /// is included in the returned array. Dropping the whole file (rather than the individual edit) keeps a
    /// logical change atomic, and returning the result inline means a caller cannot forget to check it or
    /// accidentally emit a partial, corrupting change.
    /// Note: after calling this, the Tracker object must be discarded!
    /// </summary>
    public (Dictionary<RootedFilePath, TextEdit[]> changes, RootedFilePath[] unmappable) GetChanges()
    {
        finishDeleteDeclarations();
        finishNodesWithInsertionsAtStart();
        var textChanges = getTextChangesFromChanges();
        // !!! changes for new files
        if (unmappableFiles.Count == 0)
        {
            return (textChanges, []);
        }
        var unmappable = new RootedFilePath[unmappableFiles.Count];
        unmappableFiles.CopyTo(unmappable);
        foreach (var fileName in unmappable)
        {
            textChanges.Remove(fileName);
        }
        GoSort.SortFunc<RootedFilePath>(unmappable, static (a, b) => a.Compare(b));
        return (textChanges, unmappable);
    }

    /// <summary>
    /// fromLSPEditRange converts an LSP range to a source file range. For a content-mapped file, an original
    /// range may have several projections; this selects the one belonging to sourceFile. A range with no exact
    /// projection cannot be written back and marks the file unmappable.
    /// </summary>
    private TextRange fromLSPEditRange(SourceFile sourceFile, Range lsprotoRange)
    {
        var spans = converters.FromLSPRangeForSourceFile(sourceFile, lsprotoRange, Feature.All);
        foreach (var span in spans)
        {
            if (span.Fidelity.IsExact() && span.Script == sourceFile)
            {
                return span.Span;
            }
        }
        unmappableFiles.Add(sourceFile.OriginalFileName());
        return spans.Length > 0 ? spans[0].Span : new TextRange(0, 0);
    }

    /// <summary>
    /// toLSPEditRange converts a source file range to an LSP range. For a content-mapped file, the range is
    /// mapped back to the original document. If it does not fall entirely within a single verbatim span, the
    /// edit cannot be represented safely: the file is recorded so GetChanges drops its edits, and a best-effort
    /// range is returned so the accumulated edits stay well-formed.
    /// </summary>
    private Range toLSPEditRange(SourceFile sourceFile, TextRange textRange)
    {
        var (r, fidelity) = converters.ToLSPRange(sourceFile, textRange);
        if (!fidelity.IsExact())
        {
            unmappableFiles.Add(sourceFile.OriginalFileName());
        }
        return r;
    }

    /// <summary>What Go uses without options: defaults to `useNonAdjustedPositions`</summary>
    private static readonly NodeOptions s_useNonAdjustedPositions = new()
    {
        LeadingTriviaOption = LeadingTriviaOption.Exclude,
        TrailingTriviaOption = TrailingTriviaOption.Exclude,
    };

    public void ReplaceNode(SourceFile sourceFile, Node oldNode, Node newNode, NodeOptions? options = null)
    {
        var opts = options ?? s_useNonAdjustedPositions;
        ReplaceRange(sourceFile, GetAdjustedRange(sourceFile, oldNode, oldNode, opts.LeadingTriviaOption, opts.TrailingTriviaOption), newNode, opts);
    }

    public void ReplaceNodeWithNodes(SourceFile sourceFile, Node oldNode, Node[] newNodes, NodeOptions? options = null)
    {
        var opts = options ?? s_useNonAdjustedPositions;
        ReplaceRangeWithNodes(sourceFile, GetAdjustedRange(sourceFile, oldNode, oldNode, opts.LeadingTriviaOption, opts.TrailingTriviaOption), newNodes, opts);
    }

    /// <summary>ReplaceRange replaces textRange in sourceFile with newNode.</summary>
    public void ReplaceRange(SourceFile sourceFile, TextRange textRange, Node newNode, NodeOptions options) =>
        changes.Add(sourceFile, new trackerEdit { kind = trackerEditKind.ReplaceWithSingleNode, TextRange = textRange, options = options, Node = newNode });

    /// <summary>
    /// ReplaceRangeWithText replaces an LSP range with text. For a content-mapped file, the LSP range is in the
    /// original document; text may be placed at any exact projection because it does not need formatting context.
    /// </summary>
    public void ReplaceRangeWithText(SourceFile sourceFile, Range lsprotoRange, string text) =>
        ReplaceTextRangeWithText(sourceFile, fromLSPEditRange(sourceFile, lsprotoRange), text);

    /// <summary>
    /// ReplaceTextRangeWithText replaces textRange in sourceFile with text. For a content-mapped file, GetChanges
    /// maps the range back to the original document and drops the file if the edit cannot be represented there.
    /// </summary>
    public void ReplaceTextRangeWithText(SourceFile sourceFile, TextRange textRange, string text) =>
        changes.Add(sourceFile, new trackerEdit { kind = trackerEditKind.Text, TextRange = textRange, NewText = text });

    /// <summary>ReplaceRangeWithNodes replaces textRange in sourceFile with newNodes.</summary>
    public void ReplaceRangeWithNodes(SourceFile sourceFile, TextRange textRange, Node[] newNodes, NodeOptions options)
    {
        if (newNodes.Length == 1)
        {
            ReplaceRange(sourceFile, textRange, newNodes[0], options);
            return;
        }
        changes.Add(sourceFile, new trackerEdit { kind = trackerEditKind.ReplaceWithMultipleNodes, TextRange = textRange, nodes = newNodes, options = options });
    }

    /// <summary>insertTextAt inserts text at an offset in sourceFile.</summary>
    private void insertTextAt(SourceFile sourceFile, int pos, string text) =>
        ReplaceTextRangeWithText(sourceFile, new TextRange(pos, pos), text);

    /// <summary>InsertText inserts text at an LSP position.</summary>
    public void InsertText(SourceFile sourceFile, Position pos, string text) =>
        ReplaceRangeWithText(sourceFile, new Range(pos, pos), text);

    public void InsertNodeAt(SourceFile sourceFile, int pos, Node newNode, NodeOptions options) =>
        ReplaceRange(sourceFile, new TextRange(pos, pos), newNode, options);

    public void InsertNodesAt(SourceFile sourceFile, int pos, Node[] newNodes, NodeOptions options) =>
        ReplaceRangeWithNodes(sourceFile, new TextRange(pos, pos), newNodes, options);

    public void InsertNodeAfter(SourceFile sourceFile, Node after, Node newNode)
    {
        int endPosition = endPosForInsertNodeAfter(sourceFile, after, newNode);
        InsertNodeAt(sourceFile, endPosition, newNode, getInsertNodeAfterOptions(sourceFile, after));
    }

    public void InsertNodesAfter(SourceFile sourceFile, Node after, Node[] newNodes)
    {
        int endPosition = endPosForInsertNodeAfter(sourceFile, after, newNodes[0]);
        InsertNodesAt(sourceFile, endPosition, newNodes, getInsertNodeAfterOptions(sourceFile, after));
    }

    public void InsertNodeBefore(SourceFile sourceFile, Node before, Node newNode, bool blankLineBetween, LeadingTriviaOption leadingTriviaOption) =>
        InsertNodeAt(sourceFile, getAdjustedStartPosition(sourceFile, before, leadingTriviaOption, false), newNode, getOptionsForInsertNodeBefore(before, newNode, blankLineBetween));

    /// <summary>
    /// TryInsertTypeAnnotation inserts a type annotation after the appropriate position on a node
    /// (after the close paren for function-like, after the name/exclamation/question for variable-like).
    /// Returns true if successful.
    /// </summary>
    public bool TryInsertTypeAnnotation(SourceFile sourceFile, Node node, Node typeNode)
    {
        Node endNode;
        if (IsFunctionLike(node))
        {
            endNode = FindChildOfKind(node, Kind.CloseParenToken, sourceFile);
            if (endNode == null)
            {
                if (!IsArrowFunction(node))
                {
                    return false;
                }
                // If no `)`, is an arrow function `x => x`, so use the end of the first parameter
                if (node.Parameters() is not [var firstParam, ..])
                {
                    return false;
                }
                endNode = firstParam;
            }
        }
        else
        {
            endNode = node.Kind switch
            {
                Kind.VariableDeclaration => node.AsVariableDeclaration().ExclamationToken,
                Kind.PropertySignature => node.AsPropertySignatureDeclaration().PostfixToken,
                Kind.PropertyDeclaration => node.AsPropertyDeclaration().PostfixToken,
                Kind.Parameter => node.AsParameterDeclaration().QuestionToken,
                _ => null,
            };
            endNode ??= node.Name();
        }
        if (endNode == null)
        {
            return false;
        }
        InsertNodeAt(sourceFile, endNode.End(), typeNode, new NodeOptions { Prefix = ": " });
        return true;
    }

    /// <summary>
    /// ParenthesizeArrowParameters wraps the parameters of a paren-less arrow function in `(` and `)`.
    /// This is a no-op if the arrow function already has parens.
    /// </summary>
    public void ParenthesizeArrowParameters(SourceFile sourceFile, Node arrowFunc)
    {
        if (FindChildOfKind(arrowFunc, Kind.CloseParenToken, sourceFile) != null)
        {
            return;
        }
        if (arrowFunc.Parameters() is not { Length: > 0 } parameters)
        {
            return;
        }
        insertTextAt(sourceFile, GetStartOfNode(parameters[0], sourceFile, false), "(");
        insertTextAt(sourceFile, parameters[^1].End(), ")");
    }

    /// <summary>InsertModifierBefore inserts a modifier token (like 'type') before a node with a trailing space.</summary>
    public void InsertModifierBefore(SourceFile sourceFile, Kind modifier, Node before)
    {
        int pos = GetStartOfNode(before, sourceFile, false);
        InsertNodeAt(sourceFile, pos, newTokenAt(modifier, new TextRange(pos, pos), before.Parent), new NodeOptions { Suffix = " " });
    }

    private Node newTokenAt(Kind kind, TextRange loc, Node parent)
    {
        var token = NodeFactory.NewToken(kind);
        token.Loc = loc;
        token.Parent = parent;
        return token;
    }

    /// <summary>
    /// Delete queues a node for deletion with smart handling of list items, imports, etc.
    /// The actual deletion happens in finishDeleteDeclarations during GetChanges.
    /// </summary>
    public void Delete(SourceFile sourceFile, Node node) => deletedNodes.Add((sourceFile, node));

    /// <summary>DeleteRange deletes a text range from the source file.</summary>
    public void DeleteRange(SourceFile sourceFile, TextRange textRange) => ReplaceTextRangeWithText(sourceFile, textRange, "");

    /// <summary>
    /// DeleteNode deletes a node immediately with specified trivia options.
    /// Stop! Consider using Delete instead, which has logic for deleting nodes from delimited lists.
    /// </summary>
    public void DeleteNode(SourceFile sourceFile, Node node, LeadingTriviaOption leadingTrivia, TrailingTriviaOption trailingTrivia) =>
        ReplaceTextRangeWithText(sourceFile, GetAdjustedRange(sourceFile, node, node, leadingTrivia, trailingTrivia), "");

    /// <summary>DeleteNodeRange deletes a range of nodes with specified trivia options.</summary>
    public void DeleteNodeRange(SourceFile sourceFile, Node startNode, Node endNode, LeadingTriviaOption leadingTrivia, TrailingTriviaOption trailingTrivia) =>
        ReplaceTextRangeWithText(sourceFile, GetAdjustedRange(sourceFile, startNode, endNode, leadingTrivia, trailingTrivia), "");

    /// <summary>finishDeleteDeclarations processes all queued deletions with smart handling for lists and trailing commas.</summary>
    private void finishDeleteDeclarations()
    {
        var deletedNodesInLists = new HashSet<Node>();

        foreach (var deleted in deletedNodes)
        {
            // Skip if this node is contained within another deleted node
            bool isContained = false;
            foreach (var other in deletedNodes)
            {
                if (other.sourceFile == deleted.sourceFile && other.node != deleted.node &&
                    rangeContainsRangeExclusive(other.node, deleted.node))
                {
                    isContained = true;
                    break;
                }
            }
            if (isContained)
            {
                continue;
            }

            deleteDeclaration(deletedNodesInLists, deleted.sourceFile, deleted.node);
        }

        // Handle trailing commas for last elements in lists
        foreach (var node in deletedNodesInLists)
        {
            var sourceFile = GetSourceFileOfNode(node);
            var nodes = GetContainingList(node, sourceFile)?.Nodes ?? default;
            if (nodes == null || node != nodes[^1])
            {
                continue;
            }

            int lastNonDeletedIndex = nodes.Length - 2;
            while (lastNonDeletedIndex >= 0 && deletedNodesInLists.Contains(nodes[lastNonDeletedIndex]))
            {
                lastNonDeletedIndex--;
            }

            if (lastNonDeletedIndex != -1)
            {
                int start = nodes[lastNonDeletedIndex].End();
                int end = startPositionToDeleteNodeInList(sourceFile, nodes[lastNonDeletedIndex + 1]);
                ReplaceTextRangeWithText(sourceFile, new TextRange(start, end), "");
            }
        }
    }

    private int endPosForInsertNodeAfter(SourceFile sourceFile, Node after, Node newNode)
    {
        if (needSemicolonBetween(after, newNode) && sourceFile.Text()[after.End() - 1] != ';')
        {
            // check if previous statement ends with semicolon
            // if not - insert semicolon to preserve the code from changing the meaning due to ASI
            var endRange = new TextRange(after.End(), after.End());
            ReplaceRange(sourceFile, endRange, newTokenAt(Kind.SemicolonToken, endRange, after.Parent), default);
        }
        return getAdjustedEndPosition(sourceFile, after, TrailingTriviaOption.None);
    }

    /// <summary>
    /// This function should be used to insert nodes in lists when nodes don't carry separators as the part of the node range,
    /// i.e. arguments in arguments lists, parameters in parameter lists etc.
    /// Note that separators are part of the node in statements and class elements.
    /// </summary>
    public void InsertNodeInListAfter(SourceFile sourceFile, Node after, Node newNode, NodeList containingList = null)
    {
        containingList ??= GetContainingList(after, sourceFile);
        if (containingList == null)
        {
            // Debug.fail("node is not a list element")
            return;
        }
        int index = Array.IndexOf(containingList.Nodes, after);
        if (index < 0)
        {
            return;
        }
        string text = sourceFile.Text();
        int end = after.End();
        if (index != containingList.Nodes.Length - 1)
        {
            // any element except the last one
            // use next sibling as an anchor
            var nextToken = GetTokenAtPosition(sourceFile, after.End());
            if (nextToken != null && isSeparator(after, nextToken))
            {
                // for list
                // a, b, c
                // create change for adding 'e' after 'a' as
                // - find start of next element after a (it is b)
                // - use next element start as start and end position in final change
                // - build text of change by formatting the text of node + whitespace trivia of b

                // in multiline case it will work as
                //   a,
                //   b,
                //   c,
                // result - '*' denotes leading trivia that will be inserted after new text (displayed as '#')
                //   a,
                //   insertedtext<separator>#
                // ###b,
                //   c,
                var nextNode = containingList.Nodes[index + 1];
                int startPos = ScannerUtil.SkipTriviaEx(text, nextNode.Pos(), s_stopAtComments);

                // write separator and leading trivia of the next element as suffix
                string suffix = ScannerUtil.TokenToString(nextToken.Kind) + text[nextToken.End()..startPos];
                InsertNodeAt(sourceFile, startPos, newNode, new NodeOptions { Suffix = suffix });
            }
            return;
        }

        int afterStart = GetStartOfNode(after, sourceFile, false);
        int afterStartLinePosition = GetLineStartPositionForPosition(afterStart, sourceFile);

        // insert element after the last element in the list that has more than one item
        // pick the element preceding the after element to:
        // - pick the separator
        // - determine if list is a multiline
        bool multilineList = false;

        // if list has only one element then we'll format is as multiline if node has comment in trailing trivia, or as singleline otherwise
        // i.e. var x = 1 // this is x
        //     | new element will be inserted at this position
        var separator = Kind.CommaToken; // SyntaxKind.CommaToken | SyntaxKind.SemicolonToken
        if (containingList.Nodes.Length != 1)
        {
            // otherwise, if list has more than one element, pick separator from the list
            var tokenBeforeInsertPosition = FindPrecedingToken(sourceFile, after.Pos());
            separator = isSeparator(after, tokenBeforeInsertPosition) ? tokenBeforeInsertPosition.Kind : Kind.CommaToken;
            // determine if list is multiline by checking lines of after element and element that precedes it.
            int afterMinusOneStartLinePosition = GetLineStartPositionForPosition(GetStartOfNode(containingList.Nodes[index - 1], sourceFile, false), sourceFile);
            multilineList = afterMinusOneStartLinePosition != afterStartLinePosition;
        }
        if (hasCommentsBeforeLineBreak(text, after.End()) || !positionsAreOnSameLine(containingList.Pos(), containingList.End(), sourceFile))
        {
            // in this case we'll always treat containing list as multiline
            multilineList = true;
        }
        string separatorString = ScannerUtil.TokenToString(separator);
        if (multilineList)
        {
            // insert separator immediately following the 'after' node to preserve comments in trailing trivia
            var separatorToken = newTokenAt(separator, new TextRange(end, end + separatorString.Length), after.Parent);
            ReplaceRange(sourceFile, new TextRange(end, end), separatorToken, default);
            // use the same indentation as 'after' item
            int indentation = FindFirstNonWhitespaceColumn(afterStartLinePosition, afterStart, sourceFile, formatSettings);
            // insert element before the line break on the line that contains 'after' element
            int insertPos = ScannerUtil.SkipTriviaEx(text, end, s_stopAfterLineBreak);
            // find position before "\n" or "\r\n"
            while (insertPos != end && isLineBreakAt(text, insertPos - 1))
            {
                insertPos--;
            }
            ReplaceRange(sourceFile, new TextRange(insertPos, insertPos), newNode, new NodeOptions { indentation = indentation, Prefix = newLine });
        }
        else
        {
            ReplaceRange(sourceFile, new TextRange(end, end), newNode, new NodeOptions { Prefix = separatorString + " " });
        }
    }

    /// <summary>InsertImportSpecifierAtIndex inserts a new import specifier at the specified index in a NamedImports list</summary>
    public void InsertImportSpecifierAtIndex(SourceFile sourceFile, Node newSpecifier, Node namedImports, int index)
    {
        var elements = namedImports.AsNamedImports().Elements.Nodes;

        var prevSpecifier = index > 0 && index - 1 < elements.Length ? elements[index - 1] : null;
        if (prevSpecifier != null)
        {
            InsertNodeInListAfter(sourceFile, prevSpecifier, newSpecifier);
        }
        else
        {
            InsertNodeBefore(
                sourceFile,
                elements[0],
                newSpecifier,
                !positionsAreOnSameLine(GetStartOfNode(elements[0], sourceFile, false), GetStartOfNode(namedImports.Parent.Parent, sourceFile, false), sourceFile),
                LeadingTriviaOption.None);
        }
    }

    public void InsertAtTopOfFile(SourceFile sourceFile, Node[] insert, bool blankLineBetween)
    {
        if (insert.Length == 0)
        {
            return;
        }

        int pos = getInsertionPositionAtSourceFileTop(sourceFile);
        int originalPos = pos;
        // A content mapper may synthesize a header. Advance to the first writable segment so the insertion
        // maps exactly to the original file, and use its original position when deciding leading trivia.
        foreach (var segment in sourceFile.SpanMap()?.Segments() ?? [])
        {
            if (segment.Kind != SpanMapping.Kind.Verbatim || segment.VirtualEnd <= pos)
            {
                continue;
            }
            pos = Math.Max(pos, segment.VirtualStart);
            originalPos = segment.OriginalStart + pos - segment.VirtualStart;
            break;
        }
        string prefix = originalPos != 0 ? newLine : "";
        string suffix = sourceFile.Text().Length == 0 || !isLineBreakAt(sourceFile.Text(), pos) ? newLine : "";
        if (blankLineBetween)
        {
            suffix += newLine;
        }

        InsertNodesAt(sourceFile, pos, insert, new NodeOptions { Prefix = prefix, Suffix = suffix });
    }

    public void InsertMemberAtStart(SourceFile sourceFile, Node node, Node newElement) => insertNodeAtStartWorker(sourceFile, node, newElement);

    private void insertNodeAtStartWorker(SourceFile sourceFile, Node node, Node newElement)
    {
        int indentation = tryComputeIndentationFromExistingMembers(sourceFile, node);
        if (indentation < 0)
        {
            indentation = tryComputeIndentationForNewMember(sourceFile, node);
        }

        var members = getMembersOrProperties(node);
        if (members == null)
        {
            return;
        }

        InsertNodeAt(sourceFile, members.Pos(), newElement, getInsertNodeAtStartInsertOptions(sourceFile, node, indentation));
    }

    private int tryComputeIndentationForNewMember(SourceFile sourceFile, Node node)
    {
        int nodeStart = GetStartOfNode(node, sourceFile, false);
        int lineStart = GetLineStartPositionForPosition(nodeStart, sourceFile);

        int tabSize = formatSettings.TabSize;
        if (tabSize <= 0)
        {
            tabSize = 4;
        }

        int indentSize = formatSettings.IndentSize;
        if (indentSize <= 0)
        {
            indentSize = 4;
        }
        return Math.Max(findIndentationColumn(sourceFile.Text(), lineStart, nodeStart, tabSize), 0) + indentSize;
    }

    private int tryComputeIndentationFromExistingMembers(SourceFile sourceFile, Node node)
    {
        var members = getMembersOrProperties(node);
        if (members == null)
        {
            return -1;
        }

        int indentation = -1;
        string text = sourceFile.Text();
        int tabSize = formatSettings.TabSize;
        var last = node;

        if (tabSize <= 0)
        {
            tabSize = 4;
        }

        foreach (var member in members.Nodes)
        {
            if (member == null)
            {
                continue;
            }
            if (PrinterUtil.RangeStartPositionsAreOnSameLine(last.Loc, member.Loc, sourceFile))
            {
                return -1;
            }

            int memberStart = GetStartOfNode(member, sourceFile, false);
            int lineStart = GetLineStartPositionForPosition(memberStart, sourceFile);
            int column = findIndentationColumn(text, lineStart, memberStart, tabSize);
            if (column < 0 || indentation >= 0 && indentation != column)
            {
                return -1;
            }

            indentation = column;
            last = member;
        }

        return indentation;
    }

    private NodeOptions getInsertNodeAfterOptions(SourceFile sourceFile, Node node)
    {
        NodeOptions options;
        switch (node.Kind)
        {
            case Kind.Parameter:
                // default opts
                options = default;
                break;
            case Kind.ClassDeclaration:
            case Kind.ModuleDeclaration:
                options = new NodeOptions { Prefix = newLine, Suffix = newLine };
                break;

            case Kind.VariableDeclaration:
            case Kind.StringLiteral:
            case Kind.Identifier:
                options = new NodeOptions { Prefix = ", " };
                break;

            case Kind.PropertyAssignment:
                options = new NodeOptions { Suffix = "," + newLine };
                break;

            case Kind.ExportKeyword:
                options = new NodeOptions { Prefix = " " };
                break;

            default:
                if (!(IsStatement(node) || IsClassOrTypeElement(node)))
                {
                    // Else we haven't handled this kind of node yet -- add it
                    throw new InvalidOperationException("unimplemented node type " + node.Kind + " in changeTracker.getInsertNodeAfterOptions");
                }
                options = new NodeOptions { Suffix = newLine };
                break;
        }
        if (node.End() == sourceFile.End() && IsStatement(node))
        {
            options = options with { Prefix = newLine + options.Prefix };
        }

        return options;
    }

    private NodeOptions getOptionsForInsertNodeBefore(Node before, Node inserted, bool blankLineBetween)
    {
        if (IsStatement(before) || IsClassOrTypeElement(before))
        {
            return new NodeOptions { Suffix = blankLineBetween ? newLine + newLine : newLine };
        }
        switch (before.Kind)
        {
            case Kind.VariableDeclaration:
                // insert `x = 1, ` into `const x = 1, y = 2;
                return new NodeOptions { Suffix = ", " };
            case Kind.Parameter:
                return inserted.Kind == Kind.Parameter ? new NodeOptions { Suffix = ", " } : default;
            case Kind.StringLiteral when before.Parent != null && before.Parent.Kind == Kind.ImportDeclaration:
            case Kind.NamedImports:
                return new NodeOptions { Suffix = ", " };
            case Kind.ImportSpecifier:
                return new NodeOptions { Suffix = "," + (blankLineBetween ? newLine : " ") };
        }
        // We haven't handled this kind of node yet -- add it
        throw new InvalidOperationException("unimplemented node type " + before.Kind + " in changeTracker.getOptionsForInsertNodeBefore");
    }

    private NodeOptions getInsertNodeAtStartInsertOptions(SourceFile sourceFile, Node node, int indentation)
    {
        bool hasPreviousInsertion = !nodesWithInsertionsAtStart.TryAdd(node, sourceFile);

        var members = getMembersOrProperties(node);
        bool isObjectLiteral = IsObjectLiteralExpression(node);
        bool isJSON = IsJsonSourceFile(sourceFile);

        bool hasMembers = members != null && members.Nodes.Length > 0;

        bool insertTrailingComma = isObjectLiteral && (hasMembers || !isJSON);
        bool insertLeadingComma = isObjectLiteral && isJSON && !hasMembers && hasPreviousInsertion;

        string suffix = "";
        if (insertTrailingComma)
        {
            suffix = ",";
        }
        else if (IsInterfaceDeclaration(node) && !hasMembers)
        {
            suffix = ";";
        }

        string prefix = newLine;
        if (insertLeadingComma)
        {
            prefix = "," + prefix;
        }

        return new NodeOptions { indentation = indentation, Prefix = prefix, Suffix = suffix };
    }

    private void finishNodesWithInsertionsAtStart()
    {
        foreach (var (node, sourceFile) in nodesWithInsertionsAtStart)
        {
            var openBrace = FindChildOfKind(node, Kind.OpenBraceToken, sourceFile);
            if (openBrace == null)
            {
                continue;
            }

            var closeBrace = FindChildOfKind(node, Kind.CloseBraceToken, sourceFile);
            if (closeBrace == null)
            {
                continue;
            }

            var members = getMembersOrProperties(node);
            bool isEmpty = members == null || members.Nodes.Length == 0;
            bool isSingleLine = positionsAreOnSameLine(openBrace.End(), closeBrace.End(), sourceFile);

            if (isEmpty && isSingleLine && openBrace.End() != closeBrace.End() - 1)
            {
                DeleteRange(sourceFile, new TextRange(openBrace.End(), closeBrace.End() - 1));
            }

            if (isSingleLine)
            {
                insertTextAt(sourceFile, closeBrace.End() - 1, newLine);
            }
        }
    }

    private static NodeList getMembersOrProperties(Node node) =>
        IsObjectLiteralExpression(node) ? node.PropertyList() : node.MemberList();

    private static bool rangeContainsRangeExclusive(Node outer, Node inner) => outer.Pos() < inner.Pos() && inner.End() < outer.End();

    private static bool isSeparator(Node node, Node candidate) =>
        candidate != null && node.Parent != null &&
        (candidate.Kind == Kind.CommaToken || candidate.Kind == Kind.SemicolonToken && node.Parent.Kind == Kind.ObjectLiteralExpression);

    /// <summary>
    /// Go looks at single bytes in this package, so it finds the ASCII line breaks (and white space, in
    /// findIndentationColumn) only.
    /// </summary>
    private static bool isLineBreakAt(string text, int pos) => text[pos] is '\n' or '\r';

    private static int findIndentationColumn(string text, int lineStart, int memberStart, int tabSize)
    {
        int column = 0;

        for (int i = lineStart; i < memberStart && i < text.Length; i++)
        {
            char ch = text[i];

            if (isLineBreakAt(text, i))
            {
                return -1;
            }
            if (!char.IsAscii(ch) || !StringUtil.IsWhiteSpaceSingleLine(ch))
            {
                return column;
            }
            column = advanceIndentationColumn(column, ch, tabSize);
        }

        return column;
    }

    private static int advanceIndentationColumn(int column, char ch, int tabSize) =>
        ch == '\t' ? column + tabSize - column % tabSize : column + 1;
}
