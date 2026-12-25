// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (comments, source maps, name generation, scoped
// operations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Comments
    //

    internal commentState? emitCommentsBeforeNode(Node node)
    {
        if (!shouldEmitComments(node))
        {
            return null;
        }

        var emitFlags = emitContext.EmitFlags(node);
        var commentRange = emitContext.CommentRange(node);
        var containerPos = this.containerPos;
        var containerEnd = this.containerEnd;
        var declarationListContainerEnd = this.declarationListContainerEnd;

        // Emit leading comments
        emitLeadingCommentsOfNode(node, emitFlags, commentRange);
        emitLeadingSyntheticCommentsOfNode(node, emitFlags);
        if ((emitFlags & EFNoNestedComments) != 0)
        {
            commentsDisabled = true;
        }

        return new commentState(emitFlags, commentRange, containerPos, containerEnd, declarationListContainerEnd);
    }

    internal void emitCommentsAfterNode(Node node, commentState? state)
    {
        if (state is not { } s)
        {
            return;
        }

        var emitFlags = s.emitFlags;
        var commentRange = s.commentRange;
        var containerPos = s.containerPos;
        var containerEnd = s.containerEnd;
        var declarationListContainerEnd = s.declarationListContainerEnd;

        // Emit trailing comments
        if ((emitFlags & EFNoNestedComments) != 0)
        {
            commentsDisabled = false;
        }

        emitTrailingSyntheticCommentsOfNode(node, emitFlags);
        emitTrailingCommentsOfNode(node, emitFlags, commentRange, containerPos, containerEnd, declarationListContainerEnd);

        // Preserve comments from erased type annotation
        var typeNode = emitContext.GetTypeNode(node);
        if (typeNode != null)
        {
            emitTrailingCommentsOfNode(node, emitFlags, typeNode.Loc, containerPos, containerEnd, declarationListContainerEnd);
        }
    }

    internal (commentState? state, int pos) emitCommentsBeforeToken(Kind token, int pos, Node contextNode, tokenEmitFlags flags)
    {
        if ((flags & tefNoComments) != 0 || commentsDisabled)
        {
            // Still skip trivia so that the returned pos correctly identifies the token position.
            // This is needed for trailing source map positions (writeTokenText advances pos by token length).
            if (currentSourceFile != null && !AstUtil.PositionIsSynthesized(pos))
            {
                pos = ScannerUtil.SkipTrivia(currentSourceFile.Text(), pos);
            }
            return (null, pos);
        }

        var startPos = pos;
        if (currentSourceFile != null)
        {
            pos = ScannerUtil.SkipTrivia(currentSourceFile.Text(), startPos);
        }

        var node = emitContext.ParseNode(contextNode);
        var isSimilarNode = node != null && node.Kind == contextNode.Kind;
        if (!isSimilarNode)
        {
            return (null, pos);
        }

        if (contextNode.Pos() != startPos)
        {
            var indentLeading = (flags & tefIndentLeadingComments) != 0;
            var needsIndent = indentLeading && currentSourceFile != null && !PrinterUtil.PositionsAreOnSameLine(startPos, pos, currentSourceFile);
            increaseIndentIf(needsIndent);
            emitLeadingComments(startPos, false /*elided*/);
            decreaseIndentIf(needsIndent);
        }

        // Go: p.commentStateArena.New() — a zero-valued, non-nil state.
        return (new commentState(), pos);
    }

    internal void emitCommentsAfterToken(Kind token, int pos, Node contextNode, commentState? state)
    {
        if (state == null)
        {
            return;
        }

        if (contextNode.End() != pos)
        {
            var isJsxExprContext = contextNode.Kind == Kind.JsxExpression;
            emitTrailingComments(pos, isJsxExprContext ? commentSeparator.None : commentSeparator.Before);
        }
    }

    internal commentState? emitDetachedCommentsBeforeStatementList(Node node, TextRange detachedRange)
    {
        if (!shouldEmitDetachedComments(node))
        {
            return null;
        }

        var emitFlags = emitContext.EmitFlags(node);
        var containerPos = this.containerPos;
        var containerEnd = this.containerEnd;
        var declarationListContainerEnd = this.declarationListContainerEnd;
        var skipLeadingComments = AstUtil.PositionIsSynthesized(detachedRange.Pos) || (emitFlags & EFNoLeadingComments) != 0;

        if (!skipLeadingComments)
        {
            emitDetachedCommentsAndUpdateCommentsInfo(detachedRange);
        }

        if ((emitFlags & EFNoNestedComments) != 0)
        {
            commentsDisabled = true;
        }

        return new commentState(emitFlags, detachedRange, containerPos, containerEnd, declarationListContainerEnd);
    }

    internal void emitDetachedCommentsAfterStatementList(Node node, TextRange detachedRange, commentState? state)
    {
        if (state is not { } s)
        {
            return;
        }

        var emitFlags = s.emitFlags;
        var skipTrailingComments = commentsDisabled || AstUtil.PositionIsSynthesized(detachedRange.End) || (emitFlags & EFNoTrailingComments) != 0;

        if (!skipTrailingComments)
        {
            var hasWrittenComment = emitLeadingComments(detachedRange.End, false /*elided*/);
            if (hasWrittenComment && !writer.IsAtStartOfLine())
            {
                writeLine();
            }
        }
    }

    internal void emitLeadingCommentsOfNode(Node node, EmitFlags emitFlags, TextRange commentRange)
    {
        var pos = commentRange.Pos;
        var end = commentRange.End;

        // Save current container state on the stack.
        if ((!AstUtil.PositionIsSynthesized(pos) || !AstUtil.PositionIsSynthesized(end)) && pos != end)
        {
            // We have to explicitly check that the node is JsxText because if the compilerOptions.jsx is "preserve" we will not do any transformation.
            // It is expensive to walk entire tree just to set one kind of node to have no comments.
            var skipLeadingComments = AstUtil.PositionIsSynthesized(pos) || (emitFlags & EFNoLeadingComments) != 0 || node.Kind == Kind.JsxText;
            var skipTrailingComments = AstUtil.PositionIsSynthesized(end) || (emitFlags & EFNoTrailingComments) != 0 || node.Kind == Kind.JsxText;

            // Emit leading comments if the position is not synthesized and the node
            // has not opted out from emitting leading comments.
            if (!skipLeadingComments)
            {
                emitLeadingComments(pos, node.Kind == Kind.NotEmittedStatement /*elided*/);
            }

            if (!skipLeadingComments || (pos >= 0 && (emitFlags & EFNoLeadingComments) != 0))
            {
                // Advance the container position if comments get emitted or if they've been disabled explicitly using NoLeadingComments.
                containerPos = pos;
            }

            if (!skipTrailingComments || (end >= 0 && (emitFlags & EFNoTrailingComments) != 0))
            {
                // Advance the container end if comments get emitted or if they've been disabled explicitly using NoTrailingComments.
                containerEnd = end;

                // To avoid invalid comment emit in a down-level binding pattern, we
                // keep track of the last declaration list container's end
                if (node.Kind == Kind.VariableDeclarationList)
                {
                    declarationListContainerEnd = end;
                }
            }
        }
    }

    internal void emitTrailingCommentsOfNode(Node node, EmitFlags emitFlags, TextRange commentRange, int containerPos, int containerEnd, int declarationListContainerEnd)
    {
        var pos = commentRange.Pos;
        var end = commentRange.End;
        var skipTrailingComments = end < 0 || (emitFlags & EFNoTrailingComments) != 0 || node.Kind == Kind.JsxText;
        if ((!AstUtil.PositionIsSynthesized(pos) || !AstUtil.PositionIsSynthesized(end)) && pos != end)
        {
            // Restore previous container state.
            this.containerPos = containerPos;
            this.containerEnd = containerEnd;
            this.declarationListContainerEnd = declarationListContainerEnd;

            // Emit trailing comments if the position is not synthesized and the node
            // has not opted out from emitting leading comments and is an emitted node.
            if (!skipTrailingComments && node.Kind != Kind.NotEmittedStatement)
            {
                emitTrailingComments(end, commentSeparator.Before);
            }
        }
    }

    internal void emitLeadingSyntheticCommentsOfNode(Node node, EmitFlags emitFlags)
    {
        var synth = emitContext.GetSyntheticLeadingComments(node);
        if (synth == null)
        {
            return;
        }
        foreach (var c in synth)
        {
            emitLeadingSynthesizedComment(c);
        }
    }

    internal void emitLeadingSynthesizedComment(SynthesizedComment comment)
    {
        if (comment.HasLeadingNewLine || comment.Kind == Kind.SingleLineCommentTrivia)
        {
            writer.WriteLine();
        }
        writeSynthesizedComment(comment);
        if (comment.HasTrailingNewLine || comment.Kind == Kind.SingleLineCommentTrivia)
        {
            writer.WriteLine();
        }
        else
        {
            writer.WriteSpace(" ");
        }
    }

    internal void emitTrailingSyntheticCommentsOfNode(Node node, EmitFlags emitFlags)
    {
        var synth = emitContext.GetSyntheticTrailingComments(node);
        if (synth == null)
        {
            return;
        }
        foreach (var c in synth)
        {
            emitTrailingSynthesizedComment(c);
        }
    }

    internal void emitTrailingSynthesizedComment(SynthesizedComment comment)
    {
        if (comment.HasLeadingNewLine)
        {
            writer.WriteLine();
        }
        else if (!writer.IsAtStartOfLine())
        {
            writer.WriteSpace(" ");
        }
        writeSynthesizedComment(comment);
        // A single-line comment must end the line, or it would comment out the code that follows it.
        if (comment.HasTrailingNewLine || comment.Kind == Kind.SingleLineCommentTrivia)
        {
            writer.WriteLine();
        }
    }

    internal void writeSynthesizedComment(SynthesizedComment comment)
    {
        var text = PrinterUtil.formatSynthesizedComment(comment);
        int[] lineMap = null;
        if (comment.Kind == Kind.MultiLineCommentTrivia)
        {
            lineMap = CoreUtil.ComputeECMALineStarts(text);
        }
        writeCommentRangeWorker(text, lineMap, comment.Kind, CoreUtil.NewTextRange(0, text.Length));
    }

    internal bool emitLeadingComments(int pos, bool elided)
    {
        // Emit the leading comments only if the container's pos doesn't match because the container should take care of emitting these comments
        if (commentsDisabled || currentSourceFile == null || AstUtil.PositionIsSynthesized(pos) || pos == containerPos)
        {
            return false;
        }

        var tripleSlash = Tristate.TSUnknown;
        if (!elided)
        {
            if (pos == 0 && currentSourceFile != null && currentSourceFile.IsDeclarationFile)
            {
                tripleSlash = Tristate.TSFalse;
            }
        }
        else if (pos == 0)
        {
            // If the node will not be emitted in JS, remove all the comments(normal, pinned and ///) associated with the node,
            // unless it is a triple slash comment at the top of the file.
            // For Example:
            //      /// <reference-path ...>
            //      declare var x;
            //      /// <reference-path ...>
            //      interface F {}
            //  The first /// will NOT be removed while the second one will be removed even though both node will not be emitted
            tripleSlash = Tristate.TSTrue;
        }
        else
        {
            return false;
        }

        // skip detached comments
        if (detachedCommentsInfo.Len() > 0)
        {
            var info = detachedCommentsInfo.Peek();
            if (info.nodePos == pos)
            {
                pos = detachedCommentsInfo.Pop().detachedCommentEndPos;
            }
        }

        if (ScannerUtil.hasNoCommentAt(currentSourceFile.Text(), pos, false /*trailing*/))
        {
            return false;
        }

        // Go: a nil slice until the first append; the list is only allocated when a comment is kept.
        List<CommentRange> comments = null;
        foreach (var comment in ScannerUtil.GetLeadingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pos))
        {
            if (shouldWriteComment(comment) && shouldEmitCommentIfTripleSlash(comment, tripleSlash))
            {
                (comments ??= []).Add(comment);
            }
        }

        if (comments != null && comments.Count > 0 && shouldEmitNewLineBeforeLeadingCommentOfPosition(pos, comments[0].Pos()))
        {
            writeLine();
        }

        // Leading comments are emitted as /*leading comment1*/space/*leading comment*/space
        return emitComments(comments, commentSeparator.After);
    }

    internal bool shouldEmitCommentIfTripleSlash(CommentRange comment, Tristate tripleSlash)
    {
        switch (tripleSlash)
        {
            case Tristate.TSTrue:
                return isTripleSlashComment(comment);
            case Tristate.TSFalse:
                return !isTripleSlashComment(comment);
            default:
                return true;
        }
    }

    internal bool shouldEmitNewLineBeforeLeadingCommentOfPosition(int pos, int commentPos)
    {
        // If the leading comments start on different line than the start of node, write new line
        return currentSourceFile != null &&
            pos != commentPos &&
            ScannerUtil.ComputeLineOfPosition(currentSourceFile.ECMALineMap(), pos) != ScannerUtil.ComputeLineOfPosition(currentSourceFile.ECMALineMap(), commentPos);
    }

    internal void emitLeadingCommentsOfPosition(int pos)
    {
        if (commentsDisabled || pos == -1)
        {
            return;
        }

        emitLeadingComments(pos, false /*elided*/);
    }

    internal void emitTrailingComments(int pos, commentSeparator commentSeparator)
    {
        if (commentsDisabled)
        {
            return;
        }
        // Emit the trailing comments only if the container's end doesn't match because the container should take care of emitting these comments
        if (commentsDisabled || currentSourceFile == null || containerEnd != -1 && (pos == containerEnd || pos == declarationListContainerEnd))
        {
            return;
        }
        if (ScannerUtil.hasNoCommentAt(currentSourceFile.Text(), pos, true /*trailing*/))
        {
            return;
        }

        List<CommentRange> comments = null;
        foreach (var comment in ScannerUtil.GetTrailingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pos))
        {
            if (shouldWriteComment(comment))
            {
                (comments ??= []).Add(comment);
            }
        }

        // trailing comments are normally emitted as space/*trailing comment1*/space/*trailing comment2*/
        emitComments(comments, commentSeparator);
    }

    internal void emitTrailingCommentsOfPosition(int pos, bool prefixSpace, bool forceNoNewline)
    {
        if (commentsDisabled || currentSourceFile == null)
        {
            return;
        }
        if (containerEnd != -1 && (pos == containerEnd || pos == declarationListContainerEnd))
        {
            return;
        }

        List<CommentRange> comments = null;
        foreach (var comment in ScannerUtil.GetTrailingCommentRanges(emitContext.Factory.AsNodeFactory(), currentSourceFile.Text(), pos))
        {
            (comments ??= []).Add(comment);
        }
        if (comments == null || comments.Count == 0)
        {
            return;
        }

        foreach (var comment in comments)
        {
            if (prefixSpace)
            {
                if (!shouldWriteComment(comment))
                {
                    continue;
                }
                if (!writer.IsAtStartOfLine())
                {
                    writeSpace();
                }
                emitComment(comment);
                if (comment.HasTrailingNewLine)
                {
                    writeLine();
                }
                continue;
            }

            emitComment(comment);
            if (forceNoNewline)
            {
                if (comment.Kind == Kind.SingleLineCommentTrivia)
                {
                    writeLine();
                }
            }
            else if (comment.HasTrailingNewLine)
            {
                writeLine();
            }
            else
            {
                writeSpace();
            }
        }
    }

    internal void emitDetachedCommentsAndUpdateCommentsInfo(TextRange textRange)
    {
        if (currentSourceFile == null)
        {
            return;
        }
        var (currentDetachedCommentInfo, ok) = emitDetachedComments(textRange);
        if (ok)
        {
            detachedCommentsInfo.Push(currentDetachedCommentInfo);
        }
    }

    internal (detachedCommentsInfo result, bool hasResult) emitDetachedComments(TextRange textRange)
    {
        detachedCommentsInfo result = default;
        var hasResult = false;
        if (currentSourceFile == null)
        {
            return (result, hasResult);
        }

        var text = currentSourceFile.Text();
        var lineMap = currentSourceFile.ECMALineMap();

        List<CommentRange> leadingComments = null;
        if (commentsDisabled)
        {
            // removeComments is true, only reserve pinned comment at the top of file
            // For example:
            //      /*! Pinned Comment */
            //
            //      var x = 10;
            if (textRange.Pos == 0)
            {
                foreach (var comment in ScannerUtil.GetLeadingCommentRanges(emitContext.Factory.AsNodeFactory(), text, textRange.Pos))
                {
                    if (PrinterUtil.IsPinnedComment(text, comment))
                    {
                        (leadingComments ??= []).Add(comment);
                    }
                }
            }
        }
        else
        {
            // removeComments is false, just get detached as normal and bypass the process to filter comment
            leadingComments = ScannerUtil.GetLeadingCommentRanges(emitContext.Factory.AsNodeFactory(), text, textRange.Pos).ToList();
        }

        if (leadingComments != null && leadingComments.Count > 0)
        {
            List<CommentRange> detachedComments = null;
            CommentRange lastComment = default;
            for (var i = 0; i < leadingComments.Count; i++)
            {
                var comment = leadingComments[i];
                if (i > 0)
                {
                    var lastCommentLine = ScannerUtil.ComputeLineOfPosition(lineMap, lastComment.End());
                    var commentLine = ScannerUtil.ComputeLineOfPosition(lineMap, comment.Pos());

                    if (commentLine >= lastCommentLine + 2)
                    {
                        // There was a blank line between the last comment and this comment.  This
                        // comment is not part of the copyright comments.  Return what we have so
                        // far.
                        break;
                    }
                }

                (detachedComments ??= []).Add(comment);
                lastComment = comment;
            }

            if (detachedComments != null && detachedComments.Count > 0)
            {
                // All comments look like they could have been part of the copyright header.  Make
                // sure there is at least one blank line between it and the node.  If not, it's not
                // a copyright header.
                var lastCommentLine = ScannerUtil.ComputeLineOfPosition(lineMap, CoreUtil.LastOrNil(detachedComments).End());
                var nodeLine = ScannerUtil.ComputeLineOfPosition(lineMap, ScannerUtil.SkipTrivia(text, textRange.Pos));
                if (nodeLine >= lastCommentLine + 2)
                {
                    // Valid detachedComments

                    // Filter to only comments that should be written (e.g., JSDoc-style in declaration emit)
                    List<CommentRange> commentsToEmit = null;
                    foreach (var comment in detachedComments)
                    {
                        if (shouldWriteComment(comment))
                        {
                            (commentsToEmit ??= []).Add(comment);
                        }
                    }

                    if (commentsToEmit != null && commentsToEmit.Count > 0)
                    {
                        if (shouldEmitNewLineBeforeLeadingCommentOfPosition(textRange.Pos, commentsToEmit[0].Pos()))
                        {
                            writeLine();
                        }

                        emitComments(commentsToEmit, commentSeparator.After);
                    }
                    result = new detachedCommentsInfo { nodePos = textRange.Pos, detachedCommentEndPos = CoreUtil.LastOrNil(detachedComments).End() };
                    hasResult = true;
                }
            }
        }
        return (result, hasResult);
    }

    internal bool emitComments(List<CommentRange> comments, commentSeparator commentSeparator)
    {
        var interveningSeparator = false;
        if (comments == null || comments.Count == 0)
        {
            return false;
        }

        if (commentSeparator == commentSeparator.Before)
        {
            writeSpace();
        }

        foreach (var comment in comments)
        {
            if (interveningSeparator)
            {
                writeSpace();
                interveningSeparator = false;
            }

            emitComment(comment);

            if (comment.Kind == Kind.SingleLineCommentTrivia || comment.HasTrailingNewLine && commentSeparator != commentSeparator.None)
            {
                writeLine();
            }
            else
            {
                interveningSeparator = commentSeparator != commentSeparator.None;
            }
        }

        if (interveningSeparator && commentSeparator == commentSeparator.After)
        {
            writeSpace();
        }

        return true;
    }

    internal void emitComment(CommentRange comment)
    {
        emitPos(comment.Pos());
        writeCommentRange(comment);
        emitPos(comment.End());
    }

    internal bool isTripleSlashComment(CommentRange comment)
    {
        return currentSourceFile != null &&
            PrinterUtil.IsRecognizedTripleSlashComment(currentSourceFile.Text(), comment);
    }

    //
    // Source Maps
    //

    internal void setSourceMapSource(Source source)
    {
        if (sourceMapsDisabled)
        {
            return;
        }

        sourceMapSource = source;
        sourceMapLineCharCache = PrinterUtil.newLineCharacterCache(source);
        if (mostRecentSourceMapSource == source)
        {
            sourceMapSourceIndex = mostRecentSourceMapSourceIndex;
            return;
        }

        sourceMapSourceIsJson = source.FileName().ExtensionIs(TsPathUtil.ExtensionJson);
        if (sourceMapSourceIsJson)
        {
            return;
        }

        sourceMapSourceIndex = sourceMapGenerator.AddSource(source.FileName());
        if (Options.InlineSources)
        {
            var err = sourceMapGenerator.SetSourceContent(sourceMapSourceIndex, source.Text());
            if (err != null)
            {
                throw new InvalidOperationException(err.Message, err);
            }
        }

        mostRecentSourceMapSource = source;
        mostRecentSourceMapSourceIndex = sourceMapSourceIndex;
    }

    internal void emitPos(int pos)
    {
        if (sourceMapsDisabled || sourceMapSource == null || sourceMapGenerator == null || sourceMapSourceIsJson || AstUtil.PositionIsSynthesized(pos))
        {
            return;
        }

        var source = sourceMapSource;
        var sourceIndex = sourceMapSourceIndex;
        var lineCharCache = sourceMapLineCharCache;
        if (PrintHandlers.MapSourcePosition != null)
        {
            var (mappedSource, mappedPos, ok) = PrintHandlers.MapSourcePosition(source, pos);
            if (!ok)
            {
                var genErr = sourceMapGenerator.AddGeneratedMapping(writer.GetLine(), writer.GetColumn());
                if (genErr != null)
                {
                    throw new InvalidOperationException(genErr.Message, genErr);
                }
                return;
            }
            pos = mappedPos;
            if (mappedSource != source)
            {
                var savedSource = sourceMapSource;
                var savedSourceIndex = sourceMapSourceIndex;
                var savedSourceIsJson = sourceMapSourceIsJson;
                var savedLineCharCache = sourceMapLineCharCache;
                setSourceMapSource(mappedSource);
                sourceIndex = sourceMapSourceIndex;
                lineCharCache = sourceMapLineCharCache;
                sourceMapSource = savedSource;
                sourceMapSourceIndex = savedSourceIndex;
                sourceMapSourceIsJson = savedSourceIsJson;
                sourceMapLineCharCache = savedLineCharCache;
            }
        }

        var (sourceLine, sourceCharacter) = lineCharCache.getLineAndCharacter(pos);
        var err = sourceMapGenerator.AddSourceMapping(
            plainWriter != null ? plainWriter.GetLine() : writer.GetLine(),
            plainWriter != null ? plainWriter.GetColumn() : writer.GetColumn(),
            sourceIndex,
            sourceLine,
            sourceCharacter);
        if (err != null)
        {
            throw new InvalidOperationException(err.Message, err);
        }
    }

    // TODO: Support emitting nameIndex for source maps (Go: emitPosName, commented out).

    internal void emitSourcePos(Source source, int pos)
    {
        if (source != sourceMapSource)
        {
            var savedSourceMapSource = sourceMapSource;
            var savedSourceMapSourceIndex = sourceMapSourceIndex;
            var savedSourceMapLineCharCache = sourceMapLineCharCache;
            setSourceMapSource(source);
            emitPos(pos);
            sourceMapSource = savedSourceMapSource;
            sourceMapSourceIndex = savedSourceMapSourceIndex;
            sourceMapLineCharCache = savedSourceMapLineCharCache;
        }
        else
        {
            emitPos(pos);
        }
    }

    // TODO: Support emitting nameIndex for source maps (Go: emitSourcePosName, commented out).

    internal sourceMapState? emitSourceMapsBeforeNode(Node node)
    {
        if (!shouldEmitSourceMaps(node))
        {
            return null;
        }

        var emitFlags = emitContext.EmitFlags(node);
        var loc = emitContext.SourceMapRange(node);

        if (!AstUtil.IsNotEmittedStatement(node) &&
            (emitFlags & EFNoLeadingSourceMap) == 0 &&
            currentSourceFile != null &&
            !AstUtil.PositionIsSynthesized(loc.Pos))
        {
            emitSourcePos(sourceMapSource, ScannerUtil.SkipTrivia(currentSourceFile.Text(), loc.Pos));
        }

        if ((emitFlags & EFNoNestedSourceMaps) != 0)
        {
            sourceMapsDisabled = true;
        }

        return new sourceMapState(emitFlags, loc, false);
    }

    internal void emitSourceMapsAfterNode(Node node, sourceMapState? previousState)
    {
        if (previousState is not { } s)
        {
            return;
        }

        var emitFlags = s.emitFlags;
        var loc = s.sourceMapRange;

        if ((emitFlags & EFNoNestedSourceMaps) != 0)
        {
            sourceMapsDisabled = false;
        }

        if (!AstUtil.IsNotEmittedStatement(node) &&
            (emitFlags & EFNoTrailingSourceMap) == 0 &&
            !AstUtil.PositionIsSynthesized(loc.End))
        {
            emitSourcePos(sourceMapSource, loc.End);
        }
    }

    internal sourceMapState? emitSourceMapsBeforeToken(Kind token, int pos, Node contextNode, tokenEmitFlags flags)
    {
        if (!shouldEmitTokenSourceMaps(token, pos, contextNode, flags))
        {
            return null;
        }

        var emitFlags = emitContext.EmitFlags(contextNode);
        var (loc, hasLoc) = emitContext.TokenSourceMapRange(contextNode, token);
        if (hasLoc)
        {
            pos = loc.Pos;
        }
        if (pos >= 0 && currentSourceFile != null)
        {
            pos = ScannerUtil.SkipTrivia(currentSourceFile.Text(), pos);
        }
        if ((emitFlags & EFNoTokenLeadingSourceMaps) == 0 && pos >= 0)
        {
            emitSourcePos(sourceMapSource, pos);
        }

        return new sourceMapState(emitFlags, loc, hasLoc);
    }

    internal void emitSourceMapsAfterToken(Kind token, int pos, Node contextNode, sourceMapState? previousState)
    {
        if (previousState is not { } s)
        {
            return;
        }

        var emitFlags = s.emitFlags;
        var loc = s.sourceMapRange;
        var hasLoc = s.hasTokenSourceMapRange;
        if ((emitFlags & EFNoTokenTrailingSourceMaps) == 0)
        {
            if (hasLoc)
            {
                pos = loc.End;
            }
            if (pos >= 0)
            {
                emitSourcePos(sourceMapSource, pos);
            }
        }
    }

    //
    // Name Generation
    //

    internal bool shouldReuseTempVariableScope(Node node)
    {
        return node != null && (emitContext.EmitFlags(node) & EFReuseTempVariableScope) != 0;
    }

    internal void pushNameGenerationScope(Node node)
    {
        nameGenerator.PushScope(shouldReuseTempVariableScope(node));
    }

    internal void popNameGenerationScope(Node node)
    {
        nameGenerator.PopScope(shouldReuseTempVariableScope(node));
    }

    internal void generateAllNames(NodeList nodes)
    {
        if (nodes == null)
        {
            return;
        }
        foreach (var node in nodes.Nodes)
        {
            generateNames(node);
        }
    }

    internal void generateNames(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Block:
            case Kind.CaseClause:
            case Kind.DefaultClause:
                generateAllNames(node.StatementList());
                break;
            case Kind.LabeledStatement:
            case Kind.WithStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
                generateNames(node.Statement());
                break;
            case Kind.IfStatement:
                generateNames(node.AsIfStatement().ThenStatement);
                generateNames(node.AsIfStatement().ElseStatement);
                break;
            case Kind.ForStatement:
            case Kind.ForOfStatement:
            case Kind.ForInStatement:
                generateNames(node.Initializer());
                generateNames(node.Statement());
                break;
            case Kind.SwitchStatement:
                generateNames(node.AsSwitchStatement().CaseBlock);
                break;
            case Kind.CaseBlock:
                generateAllNames(node.AsCaseBlock().Clauses);
                break;
            case Kind.TryStatement:
                generateNames(node.AsTryStatement().TryBlock);
                generateNames(node.AsTryStatement().CatchClause);
                generateNames(node.AsTryStatement().FinallyBlock);
                break;
            case Kind.CatchClause:
                generateNames(node.AsCatchClause().VariableDeclaration);
                generateNames(node.AsCatchClause().Block);
                break;
            case Kind.VariableStatement:
                generateNames(node.AsVariableStatement().DeclarationList);
                break;
            case Kind.VariableDeclarationList:
                generateAllNames(node.AsVariableDeclarationList().Declarations);
                break;
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.ClassDeclaration:
                generateNameIfNeeded(node.Name());
                break;
            case Kind.FunctionDeclaration:
                generateNameIfNeeded(node.Name());
                if (shouldReuseTempVariableScope(node))
                {
                    generateAllNames(node.AsFunctionDeclaration().Parameters);
                    generateNames(node.AsFunctionDeclaration().Body);
                }
                break;
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
                generateAllNames(node.ElementList());
                break;
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                generateNames(node.AsImportDeclaration().ImportClause);
                break;
            case Kind.ImportClause:
                generateNameIfNeeded(node.AsImportClause().Name());
                generateNames(node.AsImportClause().NamedBindings);
                break;
            case Kind.NamespaceImport:
            case Kind.NamespaceExport:
                generateNameIfNeeded(node.Name());
                break;
            case Kind.NamedImports:
                generateAllNames(node.ElementList());
                break;
            case Kind.ImportSpecifier:
                var n = node.AsImportSpecifier();
                if (n.PropertyName != null)
                {
                    generateNameIfNeeded(n.PropertyName);
                }
                else
                {
                    generateNameIfNeeded(n.Name());
                }
                break;
        }
    }

    internal void generateAllMemberNames(NodeList nodes)
    {
        if (nodes == null)
        {
            return;
        }
        foreach (var node in nodes.Nodes)
        {
            generateMemberNames(node);
        }
    }

    internal void generateMemberNames(Node node)
    {
        if (node == null)
        {
            return;
        }
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                generateNameIfNeeded(node.Name());
                break;
        }
    }

    internal void generateNameIfNeeded(Node name)
    {
        if (name != null)
        {
            if (AstUtil.IsMemberName(name))
            {
                generateName(name);
            }
            else if (AstUtil.IsBindingPattern(name))
            {
                generateNames(name);
            }
        }
    }

    // Generate the text for a generated identifier or private identifier
    internal void generateName(Node name)
    {
        _ = nameGenerator.GenerateName(name);
    }

    // isFileLevelUniqueNameInCurrentFile is in Printer.Text.cs.

    //
    // Scoped operations
    //

    internal printerState enterNode(Node node)
    {
        var state = new printerState();

        PrintHandlers.OnBeforeEmitNode?.Invoke(node);

        state.commentState = emitCommentsBeforeNode(node);
        state.sourceMapState = emitSourceMapsBeforeNode(node);
        return state;
    }

    internal void exitNode(Node node, printerState previousState)
    {
        emitSourceMapsAfterNode(node, previousState.sourceMapState);
        emitCommentsAfterNode(node, previousState.commentState);

        PrintHandlers.OnAfterEmitNode?.Invoke(node);
    }

    internal printerState enterTokenNode(Node node, tokenEmitFlags flags)
    {
        var state = new printerState();

        PrintHandlers.OnBeforeEmitToken?.Invoke(node);

        if ((flags & tefNoComments) == 0)
        {
            state.commentState = emitCommentsBeforeNode(node);
        }
        if ((flags & tefNoSourceMaps) == 0)
        {
            state.sourceMapState = emitSourceMapsBeforeNode(node);
        }
        return state;
    }

    internal void exitTokenNode(Node node, printerState previousState)
    {
        emitSourceMapsAfterNode(node, previousState.sourceMapState);
        emitCommentsAfterNode(node, previousState.commentState);

        PrintHandlers.OnAfterEmitToken?.Invoke(node);
    }

    internal (printerState state, int pos) enterToken(Kind token, int pos, Node contextNode, tokenEmitFlags flags)
    {
        var state = new printerState();
        (state.commentState, pos) = emitCommentsBeforeToken(token, pos, contextNode, flags);
        state.sourceMapState = emitSourceMapsBeforeToken(token, pos, contextNode, flags);
        return (state, pos);
    }

    internal void exitToken(Kind token, int pos, Node contextNode, printerState previousState)
    {
        emitSourceMapsAfterToken(token, pos, contextNode, previousState.sourceMapState);
        emitCommentsAfterToken(token, pos, contextNode, previousState.commentState);
    }
}

internal enum commentSeparator : uint
{
    None = 0, // Go: commentSeparatorNone
    Before = 1, // Go: commentSeparatorBefore
    After = 2, // Go: commentSeparatorAfter
}

public static partial class PrinterUtil
{
    internal static string formatSynthesizedComment(SynthesizedComment comment)
    {
        if (comment.Kind == Kind.MultiLineCommentTrivia)
        {
            return "/*" + comment.Text + "*/";
        }
        return "//" + comment.Text;
    }
}
