// Ported from TypeScript v7.1.2: tsc/internal/ls/format.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    /// <summary>Null if one of the changes has no exact place in the file.</summary>
    internal TextEdit[]? toLSProtoTextEdits(SourceFile file, List<TextChange>? changes)
    {
        if (changes is null) return [];
        var result = new TextEdit[changes.Count];
        for (int i = 0; i < result.Length; i++)
        {
            TextChange c = changes[i];
            (Range lspRange, Fidelity fidelity) = converters.ToLSPRange(file, c.TextRange);
            if (!fidelity.IsExact()) return null;
            result[i] = new TextEdit { NewText = c.NewText, Range = lspRange };
        }
        return result;
    }

    /// <summary>Go: a pointer to a slice that may be nil, which is an empty array in JSON.</summary>
    private static (TextEditsOrNull, Exception?) formattingResult(TextEdit[]? edits) => (edits ?? [], null);

    public (TextEditsOrNull, Exception?) ProvideFormatDocument(Context ctx, DocumentUri documentURI, FormattingOptions options)
    {
        if (UserPreferences().FormatEnabled.IsFalse()) return default;
        (_, SourceFile file) = getProgramAndFile(documentURI);
        FormatCodeSettings formatOpts = LsUtilities.FromLSFormatOptions(FormatOptions(), options);
        return formattingResult(file.ContentMapper() == ""
            ? toLSProtoTextEdits(file, getFormattingEditsForDocument(ctx, file, formatOpts))
            : getFormattingEditsForMappedRange(ctx, file, formatOpts, new TextRange(0, file.OriginalText().Length)));
    }

    /// <summary>
    /// getFormattingEditsForMappedRange formats each formatting-enabled verbatim intersection with originalRange.
    /// Duplicate formatting projections are unsupported. If mappings overlap anyway, each original-text position is
    /// formatted only once, preferring the earliest and then longest applicable mapping.
    /// </summary>
    private TextEdit[] getFormattingEditsForMappedRange(Context ctx, SourceFile file, FormatCodeSettings options, TextRange originalRange)
    {
        var candidates = new List<mappedFormattingRange>();
        foreach (SourceFile projection in (SourceFile[])[file, .. file.SupplementalSourceFiles() ?? []])
        {
            if (projection.SpanMap() is not { } spanMap) continue;
            foreach (Segment segment in spanMap.Segments())
            {
                if (segment.Kind != SpanMapping.Kind.Verbatim || (segment.Features & Feature.Formatting) == 0) continue;
                int originalStart = Math.Max(originalRange.Pos, segment.OriginalStart);
                int originalEnd = Math.Min(originalRange.End, segment.OriginalEnd);
                if (originalStart < originalEnd) candidates.Add(new mappedFormattingRange(projection, segment, new TextRange(originalStart, originalEnd)));
            }
        }

        var edits = new List<TextEdit>();
        foreach (mappedFormattingRange candidate in nonOverlappingFormattingRanges(candidates))
        {
            int delta = candidate.segment.VirtualStart - candidate.segment.OriginalStart;
            var virtualRange = new TextRange(candidate.originalRange.Pos + delta, candidate.originalRange.End + delta);
            foreach (TextChange change in getFormattingEditsForRange(ctx, candidate.projection, options, virtualRange))
            {
                if (change.TextRange.Pos < virtualRange.Pos || change.TextRange.End > virtualRange.End) continue;
                (Range lspRange, Fidelity fidelity) = converters.ToLSPRangeForFeature(candidate.projection, change.TextRange, Feature.Formatting);
                if (fidelity.IsExact()) edits.Add(new TextEdit { Range = lspRange, NewText = change.NewText });
            }
        }
        GoSort.SortStableFunc(edits, static (a, b) =>
        {
            int c = LsProtoUtil.CompareRanges(a.Range, b.Range);
            return c != 0 ? c : StringUtil.CompareCodePoints(a.NewText, b.NewText);
        });
        return [.. edits];
    }

    private readonly record struct mappedFormattingRange(SourceFile projection, Segment segment, TextRange originalRange);

    /// <summary>
    /// nonOverlappingFormattingRanges chooses at most one formatting projection for each original-text position.
    /// Candidates are ordered by original start and then descending end, so a longer mapping wins when several mappings
    /// start together:
    /// <code>
    /// candidates:  [---------- A ----------)
    ///              [---- B ----)
    /// result:      [---------- A ----------)
    /// </code>
    /// Since starts are ordered, a candidate can only overlap the end of the last accepted range. Its start is trimmed to
    /// that end, preserving any uncovered suffix:
    /// <code>
    /// candidates:  [------- A -------)
    ///                     [------- B ----------)
    /// result:      [------- A -------)[-- B' --)
    /// </code>
    /// Fully covered candidates have no suffix and are discarded. The segment itself is retained so callers can translate a
    /// trimmed original range to the corresponding offset in its virtual projection.
    /// </summary>
    private static List<mappedFormattingRange> nonOverlappingFormattingRanges(List<mappedFormattingRange> candidates)
    {
        GoSort.SortStableFunc(candidates, static (a, b) =>
        {
            int c = a.originalRange.Pos.CompareTo(b.originalRange.Pos);
            return c != 0 ? c : b.originalRange.End.CompareTo(a.originalRange.End);
        });

        var result = new List<mappedFormattingRange>();
        foreach (mappedFormattingRange candidate in candidates)
        {
            TextRange range = candidate.originalRange;
            if (result.Count > 0) range = range.WithPos(Math.Max(range.Pos, result[^1].originalRange.End));
            if (range.Len > 0) result.Add(candidate with { originalRange = range });
        }
        return result;
    }

    public (TextEditsOrNull, Exception?) ProvideFormatDocumentRange(Context ctx, DocumentUri documentURI, FormattingOptions options, Range r)
    {
        if (UserPreferences().FormatEnabled.IsFalse()) return default;
        (_, SourceFile file) = getProgramAndFile(documentURI);
        FormatCodeSettings formatOpts = LsUtilities.FromLSFormatOptions(FormatOptions(), options);
        if (file.ContentMapper() != "")
        {
            return formattingResult(getFormattingEditsForMappedRange(ctx, file, formatOpts, converters.FromLSPRangeToOriginal(file, r)));
        }
        MappedSpan<SourceFile>[] ranges = converters.FromLSPRangeForSourceFile(file, r, Feature.Formatting);
        if (ranges.Length != 1 || !ranges[0].Fidelity.IsExact()) return default;
        file = ranges[0].Script;
        return formattingResult(toLSProtoTextEdits(file, getFormattingEditsForRange(ctx, file, formatOpts, ranges[0].Span)));
    }

    public (TextEditsOrNull, Exception?) ProvideFormatDocumentOnType(Context ctx, DocumentUri documentURI, FormattingOptions options, Position position, string character)
    {
        if (UserPreferences().FormatEnabled.IsFalse()) return default;
        (_, SourceFile file) = getProgramAndFile(documentURI);
        FormatCodeSettings formatOpts = LsUtilities.FromLSFormatOptions(FormatOptions(), options);
        MappedPosition<SourceFile>[] positions = converters.FromLSPPositionForSourceFile(file, position, Feature.Formatting);
        if (positions.Length != 1 || !positions[0].Fidelity.IsExact()) return default;
        file = positions[0].Script;
        return formattingResult(toLSProtoTextEdits(file, getFormattingEditsAfterKeystroke(ctx, file, formatOpts, positions[0].Position, character)));
    }

    private static List<TextChange> getFormattingEditsForRange(Context ctx, SourceFile file, FormatCodeSettings options, TextRange r) =>
        FormatUtil.FormatSelection(FormatUtil.WithFormatCodeSettings(ctx, options, options.NewLineCharacter), file, r.Pos, r.End);

    private static List<TextChange> getFormattingEditsForDocument(Context ctx, SourceFile file, FormatCodeSettings options) =>
        FormatUtil.FormatDocument(FormatUtil.WithFormatCodeSettings(ctx, options, options.NewLineCharacter), file);

    private static List<TextChange>? getFormattingEditsAfterKeystroke(Context ctx, SourceFile file, FormatCodeSettings options, int position, string key)
    {
        ctx = FormatUtil.WithFormatCodeSettings(ctx, options, options.NewLineCharacter);
        if (LanguageServiceUtil.isInComment(file, position, AstNavUtil.GetTokenAtPosition(file, position)) is not null) return null;
        return key switch
        {
            "{" => FormatUtil.FormatOnOpeningCurly(ctx, file, position),
            "}" => FormatUtil.FormatOnClosingCurly(ctx, file, position),
            ";" => FormatUtil.FormatOnSemicolon(ctx, file, position),
            "\n" => FormatUtil.FormatOnEnter(ctx, file, position),
            _ => null,
        };
    }
}

#nullable disable
public static partial class LanguageServiceUtil
{
    /// <summary>
    /// Unlike the TS implementation, this function *will not* compute default values for
    /// `precedingToken` and `tokenAtPosition`.
    /// It is the caller's responsibility to call `astnav.GetTokenAtPosition` to compute a default `tokenAtPosition`,
    /// or `astnav.FindPrecedingToken` to compute a default `precedingToken`.
    /// </summary>
    internal static CommentRange? getRangeOfEnclosingComment(SourceFile file, int position, Node precedingToken, Node tokenAtPosition)
    {
        for (var n = tokenAtPosition; n != null; n = n.Parent)
        {
            if (n.IsJSDoc())
            {
                tokenAtPosition = n.Parent;
                break;
            }
        }
        int tokenStart = AstNavUtil.GetStartOfNode(tokenAtPosition, file, false /*includeJSDoc*/);
        if (tokenStart <= position && position < tokenAtPosition.End())
        {
            return null;
        }

        // Between two consecutive tokens, all comments are either trailing on the former
        // or leading on the latter (and none are in both lists).
        if (precedingToken != null)
        {
            foreach (var commentRange in ScannerUtil.GetTrailingCommentRanges(null, file.Text(), precedingToken.End()))
            {
                if (isInCommentRange(commentRange, position, file))
                {
                    return commentRange;
                }
            }
        }
        foreach (var commentRange in getLeadingCommentRangesOfNode(tokenAtPosition, file))
        {
            if (isInCommentRange(commentRange, position, file))
            {
                return commentRange;
            }
        }
        return null;
    }

    // The end marker of a single-line comment does not include the newline character.
    // In the following case where the cursor is at `^`, we are inside a comment:
    //
    //    // asdf   ^\n
    //
    // But for closed multi-line comments, we don't want to be inside the comment in the following case:
    //
    //    /* asdf */^
    //
    // Internally, we represent the end of the comment prior to the newline and at the '/', respectively.
    //
    // However, unterminated multi-line comments lack a `/`, end at the end of the file, and *do* contain their end.
    //
    private static bool isInCommentRange(in CommentRange commentRange, int position, SourceFile file) =>
        commentRange.TextRange.ContainsExclusive(position) ||
        position == commentRange.End() &&
            (commentRange.Kind == Kind.SingleLineCommentTrivia || position == file.Text().Length);
}
