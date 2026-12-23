// Ported from TypeScript v7.1.2: tsc/internal/ls/change/trackerimpl.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.Formatting.FormatUtil;
using Kind = TsSharp.Ast.Kind;

namespace TsSharp.LanguageServices.Change;

public sealed partial class Tracker
{
    private static readonly SkipTriviaOptions s_stopAtComments = new() { StopAtComments = true };
    private static readonly SkipTriviaOptions s_stopAfterLineBreak = new() { StopAfterLineBreak = true };
    private static readonly SkipTriviaOptions s_stopAfterLineBreakOrAtComments = new() { StopAfterLineBreak = true, StopAtComments = true };

    private Dictionary<RootedFilePath, TextEdit[]> getTextChangesFromChanges()
    {
        // A content-mapped file can have several projections, each keyed separately in changes but
        // all sharing one original file. Their edits are collected together before being ordered and checked,
        // so duplicate edits are emitted once and conflicting edits are rejected regardless of map iteration
        // order.
        var byFile = new Dictionary<RootedFilePath, (List<TextEdit> edits, int projections)>();
        foreach (var (sourceFile, changesInFile) in changes.M ?? [])
        {
            var fileName = sourceFile.OriginalFileName();
            if (unmappableFiles.Contains(fileName))
            {
                continue;
            }
            // For a content-mapped file, a mapper may reorder source text relative to the original document.
            // Convert first, then sort and check for overlap in the space where edits are actually applied.
            ref var file = ref CollectionsMarshal.GetValueRefOrAddDefault(byFile, fileName, out _);
            file.edits ??= new List<TextEdit>(changesInFile.Count);
            foreach (var change in changesInFile)
            {
                // !!! targetSourceFile

                string newText = computeNewText(change, sourceFile, sourceFile);
                // span := createTextSpanFromRange(c.Range)
                // !!!
                // Filter out redundant changes.
                // if (span.length == newText.length && stringContainsAt(targetSourceFile.text, newText, span.start)) { return nil }

                file.edits.Add(new TextEdit { NewText = newText, Range = toLSPEditRange(sourceFile, change.TextRange) });
            }
            file.projections++;
        }

        var result = new Dictionary<RootedFilePath, TextEdit[]>(byFile.Count);
        foreach (var (fileName, (textChanges, projections)) in byFile)
        {
            // Converting the edits above may have found that this file cannot be represented in its original
            // text. GetChanges drops it, so its order does not matter, and the best-effort ranges left behind
            // may overlap in ways the check below would refuse.
            if (unmappableFiles.Contains(fileName))
            {
                continue;
            }
            // order changes by start position
            // If the start position is the same, put the shorter range first, since an empty range (x, x) may precede (x, y) but not vice-versa.
            GoSort.SortStableFunc(textChanges, static (a, b) => LsProtoUtil.CompareRanges(a.Range, b.Range));
            if (projections > 1)
            {
                dedupeIdenticalEdits(textChanges);
            }
            // verify that change intervals do not overlap, except possibly at end points.
            for (int i = 0; i < textChanges.Count - 1; i++)
            {
                if (textEditsConflict(textChanges[i], textChanges[i + 1], projections > 1))
                {
                    if (projections > 1)
                    {
                        // Projections of one original range disagree about how to edit it. That is a property of
                        // the mapper's output rather than a bug here, so drop the file instead of failing.
                        unmappableFiles.Add(fileName);
                        break;
                    }
                    // assert change[i].End <= change[i + 1].Start
                    throw new InvalidOperationException($"changes overlap: {textChanges[i].Range} and {textChanges[i + 1].Range}");
                }
            }
            result.Add(fileName, textChanges.ToArray());
        }
        return result;
    }

    /// <summary>
    /// dedupeIdenticalEdits drops exact duplicates from a sorted list of edits. When a mapper copies one span
    /// of the original into more than one projection, an edit computed against each projection describes the
    /// same change to the same original range; emitting it once per projection would apply it repeatedly.
    /// </summary>
    private static void dedupeIdenticalEdits(List<TextEdit> edits)
    {
        int count = 0;
        foreach (var edit in CollectionsMarshal.AsSpan(edits))
        {
            if (count > 0 && edits[count - 1].Range == edit.Range && edits[count - 1].NewText == edit.NewText)
            {
                continue;
            }
            edits[count++] = edit;
        }
        edits.RemoveRange(count, edits.Count - count);
    }

    internal static bool textEditsConflict(TextEdit a, TextEdit b, bool multipleProjections)
    {
        if (LsProtoUtil.ComparePositions(a.Range.End, b.Range.Start) > 0)
        {
            return true;
        }
        // Different insertions at the same position are ambiguous when they may come from different projections.
        return multipleProjections &&
            a.Range.Start == a.Range.End &&
            a.Range == b.Range &&
            a.NewText != b.NewText;
    }

    private string computeNewText(trackerEdit change, SourceFile targetSourceFile, SourceFile sourceFile)
    {
        switch (change.kind)
        {
            case trackerEditKind.Remove:
                return "";
            case trackerEditKind.Text:
                return change.NewText;
        }

        var positions = converters.FromLSPPositionForSourceFile(
            sourceFile,
            toLSPEditRange(sourceFile, change.TextRange).Start,
            Feature.All);
        var options = change.options;
        string result = null;
        // The original range may have multiple verbatim copies; it is safe to lose their identity only when
        // formatting at every exact projection produces the same edit.
        foreach (var mapped in positions)
        {
            if (!mapped.Fidelity.IsExact())
            {
                continue;
            }
            var projection = mapped.Script;
            int pos = mapped.Position;

            string text;
            switch (change.kind)
            {
                case trackerEditKind.ReplaceWithMultipleNodes:
                    string joiner = options.joiner;
                    if (joiner == "")
                    {
                        joiner = newLine;
                    }
                    var texts = new StringBuilder();
                    for (int i = 0; i < change.nodes.Length; i++)
                    {
                        if (i > 0)
                        {
                            texts.Append(joiner);
                        }
                        string nodeText = getFormattedTextOfNode(change.nodes[i], targetSourceFile, projection, pos, options);
                        texts.Append(nodeText, 0, nodeText.Length - (nodeText.EndsWith(newLine, StringComparison.Ordinal) ? newLine.Length : 0));
                    }
                    text = texts.ToString();
                    break;
                case trackerEditKind.ReplaceWithSingleNode:
                    text = getFormattedTextOfNode(change.Node, targetSourceFile, projection, pos, options);
                    break;
                default:
                    throw new InvalidOperationException($"change kind {change.kind} should have been handled earlier");
            }
            // Strip initial indentation if text will be inserted in the middle of the line.
            var noIndent = text.AsSpan();
            if (!(options.indentation != null || GetLineStartPositionForPosition(pos, projection) == pos))
            {
                while (noIndent.Length > 0 && CharUtil.IsSpace(noIndent[0]))
                {
                    noIndent = noIndent[1..];
                }
            }
            string candidate = string.Concat(options.Prefix, noIndent, noIndent.EndsWith(options.Suffix, StringComparison.Ordinal) ? "" : options.Suffix);
            if (result != null && candidate != result)
            {
                unmappableFiles.Add(sourceFile.OriginalFileName());
                return "";
            }
            result = candidate;
        }
        if (result == null)
        {
            unmappableFiles.Add(sourceFile.OriginalFileName());
            return "";
        }
        return reindentInsertedLines(sourceFile, change, result);
    }

    /// <summary>
    /// reindentInsertedLines fixes the indentation of a line an insertion introduces into the document the
    /// edit is applied to. The inserted text forms its own line when it ends in a newline, and that line has to
    /// pick up the indentation of the line it is being spliced into. Where the indentation goes depends on
    /// which side of the insertion point it already sits on:
    /// <list type="bullet">
    /// <item>Inserting after a line's indentation (`\t\tfoo` with the point before `foo`) leaves the inserted text
    /// indented but pushes the rest of the line down bare, so the indentation is repeated after the text.</item>
    /// <item>Inserting at the very start of a line leaves the existing text indented but puts the inserted text at
    /// column zero, so the indentation is emitted before the text.</item>
    /// </list>
    /// The indentation is read from the original text at the edit's original position, so it holds for a
    /// content-mapped file whose projection is indented differently from the document the edit is applied to.
    /// Edits carrying an explicit indentation option are left alone.
    /// </summary>
    private string reindentInsertedLines(SourceFile sourceFile, trackerEdit change, string text)
    {
        if (text == "" || change.TextRange.Pos != change.TextRange.End || change.options.indentation != null)
        {
            return text;
        }
        if (!text.EndsWith(newLine, StringComparison.Ordinal))
        {
            return text;
        }
        string original = sourceFile.OriginalText();
        int pos = change.TextRange.Pos;
        var spans = sourceFile.SpanMap();
        if (spans != null)
        {
            (pos, var fidelity) = spans.VirtualToOriginalPosition(pos);
            if (!fidelity.IsExact())
            {
                return text;
            }
        }
        if (pos < 0 || pos > original.Length)
        {
            return text;
        }
        int lineStart = original.AsSpan(0, pos).LastIndexOfAny('\r', '\n') + 1;
        var beforePoint = original.AsSpan(lineStart, pos - lineStart);
        if (beforePoint.IsEmpty)
        {
            // At the start of a line: the existing text keeps its indentation, and the inserted line needs it —
            // but only when the formatter left the text at column zero. Where the formatter already indented it
            // (inserting into a multi-line list, say), that indentation is the correct one.
            if (leadingIndentation(text) > 0)
            {
                return text;
            }
            var line = original.AsSpan(lineStart);
            return string.Concat(line[..leadingIndentation(line)], text);
        }
        if (leadingIndentation(beforePoint) != beforePoint.Length)
        {
            return text;
        }
        // Just past the indentation: the inserted line already has it, the text pushed down needs it back.
        return string.Concat(text, beforePoint);
    }

    /// <summary>The length of the indentation at the start of the text.</summary>
    private static int leadingIndentation(ReadOnlySpan<char> text)
    {
        int end = text.IndexOfAnyExcept(' ', '\t');
        return end < 0 ? text.Length : end;
    }

    private string getFormattedTextOfNode(Node nodeIn, SourceFile targetSourceFile, SourceFile sourceFile, int pos, NodeOptions options)
    {
        var (text, nodeOut) = getNonformattedText(nodeIn, targetSourceFile);
        var formatFile = PrinterUtil.CreateSyntheticSourceFile(NodeFactory, text, targetSourceFile.ParseOptions());
        // !!! if (validate) validate(node, text);
        var formatOptions = GetFormatCodeSettingsForWriting(formatSettings, targetSourceFile);

        int initialIndentation = options.indentation ??
            GetIndentation(pos, sourceFile, formatOptions, options.Prefix == newLine || GetLineStartPositionForPosition(pos, sourceFile) == pos);

        int delta = options.delta ??
            (formatOptions.IndentSize != 0 && ShouldIndentChildNode(formatOptions, nodeIn, null, null) ? formatOptions.IndentSize : 0);

        var textChanges = FormatNodeGivenIndentation(ctx, nodeOut, formatFile, targetSourceFile.LanguageVariant, initialIndentation, delta);
        return CoreUtil.ApplyBulkEdits(text, CollectionsMarshal.AsSpan(textChanges));
    }

    public static FormatCodeSettings GetFormatCodeSettingsForWriting(FormatCodeSettings options, SourceFile sourceFile)
    {
        bool shouldAutoDetectSemicolonPreference = options.Semicolons == SemicolonPreference.Ignore;
        bool shouldRemoveSemicolons = options.Semicolons == SemicolonPreference.Remove || shouldAutoDetectSemicolonPreference && !LsUtilities.ProbablyUsesSemicolons(sourceFile);
        return shouldRemoveSemicolons ? options with { Semicolons = SemicolonPreference.Remove } : options;
    }

    private (string text, Node node) getNonformattedText(Node node, SourceFile sourceFile) =>
        PrinterUtil.PrintAndPositionNode(NodeFactory, node, sourceFile, newLine, formatSettings.IndentSize, EmitContext);

    /// <summary>GetAdjustedRange computes the adjusted range for a node in a source file, accounting for trivia.</summary>
    public TextRange GetAdjustedRange(SourceFile sourceFile, Node startNode, Node endNode, LeadingTriviaOption leadingOption, TrailingTriviaOption trailingOption) =>
        new(
            getAdjustedStartPosition(sourceFile, startNode, leadingOption, false),
            getAdjustedEndPosition(sourceFile, endNode, trailingOption));

    private int getAdjustedStartPosition(SourceFile sourceFile, Node node, LeadingTriviaOption leadingOption, bool hasTrailingComment)
    {
        string text = sourceFile.Text();
        if (leadingOption == LeadingTriviaOption.JSDoc)
        {
            if (ParserUtil.GetJSDocCommentRanges(NodeFactory, null, node, text) is [var firstJSDocComment, ..])
            {
                return GetLineStartPositionForPosition(firstJSDocComment.Pos(), sourceFile);
            }
        }

        int start = GetStartOfNode(node, sourceFile, false);
        int startOfLinePos = GetLineStartPositionForPosition(start, sourceFile);

        switch (leadingOption)
        {
            case LeadingTriviaOption.Exclude:
                return start;
            case LeadingTriviaOption.StartLine:
                return node.Loc.ContainsInclusive(startOfLinePos) ? startOfLinePos : start;
        }

        int fullStart = node.Pos();
        if (fullStart == start)
        {
            return start;
        }
        int[] lineStarts = sourceFile.ECMALineMap();
        int fullStartLineIndex = ScannerUtil.ComputeLineOfPosition(lineStarts, fullStart);
        int fullStartLinePos = lineStarts[fullStartLineIndex];
        if (startOfLinePos == fullStartLinePos)
        {
            // full start and start of the node are on the same line
            //   a,     b;
            //    ^     ^
            //    |   start
            // fullstart
            // when b is replaced - we usually want to keep the leading trvia
            // when b is deleted - we delete it
            return leadingOption == LeadingTriviaOption.IncludeAll ? fullStart : start;
        }

        // if node has a trailing comments, use comment end position as the text has already been included.
        if (hasTrailingComment)
        {
            // Check first for leading comments as if the node is the first import, we want to exclude the trivia;
            // otherwise we get the trailing comments.
            var comments = ScannerUtil.GetLeadingCommentRanges(NodeFactory, text, fullStart).ToList();
            if (comments.Count == 0)
            {
                comments = ScannerUtil.GetTrailingCommentRanges(NodeFactory, text, fullStart).ToList();
            }
            if (comments.Count > 0)
            {
                return ScannerUtil.SkipTriviaEx(text, comments[0].End(), s_stopAfterLineBreakOrAtComments);
            }
        }

        // get start position of the line following the line that contains fullstart position
        // (but only if the fullstart isn't the very beginning of the file)
        int nextLineStart = fullStart > 0 ? 1 : 0;
        int adjustedStartPosition = lineStarts[fullStartLineIndex + nextLineStart];
        // skip whitespaces/newlines
        adjustedStartPosition = ScannerUtil.SkipTriviaEx(text, adjustedStartPosition, s_stopAtComments);
        return lineStarts[ScannerUtil.ComputeLineOfPosition(lineStarts, adjustedStartPosition)];
    }

    /// <summary>Return the end position of a multiline comment of it is on another line; otherwise returns 0.</summary>
    private int getEndPositionOfMultilineTrailingComment(SourceFile sourceFile, Node node, TrailingTriviaOption trailingOpt)
    {
        if (trailingOpt == TrailingTriviaOption.Include)
        {
            // If the trailing comment is a multiline comment that extends to the next lines,
            // return the end of the comment and track it for the next nodes to adjust.
            string text = sourceFile.Text();
            int[] lineStarts = sourceFile.ECMALineMap();
            int nodeEndLine = ScannerUtil.ComputeLineOfPosition(lineStarts, node.End());
            foreach (var comment in ScannerUtil.GetTrailingCommentRanges(NodeFactory, text, node.End()))
            {
                // Single line can break the loop as trivia will only be this line.
                // Comments on subsequent lines are also ignored.
                if (comment.Kind == Kind.SingleLineCommentTrivia || ScannerUtil.ComputeLineOfPosition(lineStarts, comment.Pos()) > nodeEndLine)
                {
                    break;
                }

                // Get the end line of the comment and compare against the end line of the node.
                // If the comment end line position and the multiline comment extends to multiple lines,
                // then is safe to return the end position.
                if (ScannerUtil.ComputeLineOfPosition(lineStarts, comment.End()) > nodeEndLine)
                {
                    return ScannerUtil.SkipTriviaEx(text, comment.End(), s_stopAfterLineBreakOrAtComments);
                }
            }
        }

        return 0;
    }

    private int getAdjustedEndPosition(SourceFile sourceFile, Node node, TrailingTriviaOption trailingOption)
    {
        if (trailingOption == TrailingTriviaOption.Exclude)
        {
            return node.End();
        }
        string text = sourceFile.Text();
        if (trailingOption == TrailingTriviaOption.ExcludeWhitespace)
        {
            // The end of the last comment, which is a leading one of what follows if there are any.
            int realEnd = 0;
            foreach (var comment in ScannerUtil.GetTrailingCommentRanges(NodeFactory, text, node.End()))
            {
                realEnd = comment.End();
            }
            foreach (var comment in ScannerUtil.GetLeadingCommentRanges(NodeFactory, text, node.End()))
            {
                realEnd = comment.End();
            }
            return realEnd != 0 ? realEnd : node.End();
        }

        int multilineEndPosition = getEndPositionOfMultilineTrailingComment(sourceFile, node, trailingOption);
        if (multilineEndPosition != 0)
        {
            return multilineEndPosition;
        }

        int newEnd = ScannerUtil.SkipTriviaEx(text, node.End(), s_stopAfterLineBreak);

        if (newEnd != node.End() && (trailingOption == TrailingTriviaOption.Include || isLineBreakAt(text, newEnd - 1)))
        {
            return newEnd;
        }
        return node.End();
    }

    // ============= utilities =============

    private static bool hasCommentsBeforeLineBreak(string text, int start)
    {
        foreach (char ch in text.AsSpan(start))
        {
            if (!StringUtil.IsWhiteSpaceSingleLine(ch))
            {
                return ch == '/';
            }
        }
        return false;
    }

    private static bool needSemicolonBetween(Node a, Node b) =>
        (IsPropertySignatureDeclaration(a) || IsPropertyDeclaration(a)) &&
            IsClassOrTypeElement(b) &&
            b.Name().Kind == Kind.ComputedPropertyName ||
        IsStatementButNotDeclaration(a) &&
            IsStatementButNotDeclaration(b); // TODO: only if b would start with a `(` or `[`

    private int getInsertionPositionAtSourceFileTop(SourceFile sourceFile)
    {
        Node lastPrologue = null;
        foreach (var node in sourceFile.Statements.Nodes)
        {
            if (!IsPrologueDirective(node))
            {
                break;
            }
            lastPrologue = node;
        }

        string text = sourceFile.Text();
        if (lastPrologue != null)
        {
            return advancePastLineBreak(text, lastPrologue.End());
        }

        int position = 0;
        string shebang = ScannerUtil.GetShebang(text);
        if (shebang != "")
        {
            position = advancePastLineBreak(text, shebang.Length);
        }

        // Find the first attached comment to the first node and add before it
        CommentRange? lastComment = null;
        bool pinnedOrTripleSlash = false;
        int firstNodeLine = -1;

        var statements = sourceFile.Statements.Nodes;
        int[] lineMap = sourceFile.ECMALineMap();
        foreach (var r in ScannerUtil.GetLeadingCommentRanges(NodeFactory, text, position))
        {
            if (r.Kind == Kind.MultiLineCommentTrivia
                ? PrinterUtil.IsPinnedComment(text, r)
                : PrinterUtil.IsRecognizedTripleSlashComment(text, r))
            {
                lastComment = r;
                pinnedOrTripleSlash = true;
                continue;
            }

            if (lastComment != null)
            {
                // Always insert after pinned or triple slash comments
                if (pinnedOrTripleSlash)
                {
                    break;
                }

                // There was a blank line between the last comment and this comment.
                // This comment is not part of the copyright comments
                int commentLine = ScannerUtil.ComputeLineOfPosition(lineMap, r.Pos());
                int lastCommentEndLine = ScannerUtil.ComputeLineOfPosition(lineMap, lastComment.Value.End());
                if (commentLine >= lastCommentEndLine + 2)
                {
                    break;
                }
            }

            if (statements.Length > 0)
            {
                if (firstNodeLine == -1)
                {
                    firstNodeLine = ScannerUtil.ComputeLineOfPosition(lineMap, GetStartOfNode(statements[0], sourceFile, false));
                }
                int commentEndLine = ScannerUtil.ComputeLineOfPosition(lineMap, r.End());
                if (firstNodeLine < commentEndLine + 2)
                {
                    break;
                }
            }
            lastComment = r;
            pinnedOrTripleSlash = false;
        }

        return lastComment != null ? advancePastLineBreak(text, lastComment.Value.End()) : position;
    }

    private static int advancePastLineBreak(string text, int position)
    {
        if (position < text.Length && isLineBreakAt(text, position))
        {
            position += text.AsSpan(position).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
        }
        return position;
    }
}
