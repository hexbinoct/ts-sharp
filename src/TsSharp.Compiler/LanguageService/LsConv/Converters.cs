// Ported from TypeScript v7.1.2: tsc/internal/ls/lsconv/converters.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices.LsConv;

public readonly record struct MappedSpan<T>(T Script, TextRange Span, Fidelity Fidelity) where T : Script;

public readonly record struct MappedPosition<T>(T Script, int Position, Fidelity Fidelity) where T : Script;

/// <summary>
/// Script is a source text the converters operate over. For a content-mapped file, Text() is the content
/// mapper's virtual output and SpanMap() returns the map from that output back to the original text
/// (OriginalText()); virtual ranges are then automatically converted to original coordinates (see
/// ToLSPRange). For an ordinary file SpanMap() is null and OriginalText() equals Text().
/// </summary>
public interface Script
{
    RootedFilePath FileName();
    RootedFilePath OriginalFileName();
    string Text();
    SpanMap? SpanMap();
    string OriginalText();
}

/// <summary>
/// Converts between LSP positions (line, character) and offsets in a source text.
/// <para>
/// UTF16: the offsets here are UTF-16 ones. For a client that counts in UTF-16, a character is therefore an offset minus
/// the start of its line, where Go has to scan the line; a client that counts in UTF-8 needs the scan instead.
/// </para>
/// </summary>
public sealed class Converters(PositionEncodingKind positionEncoding, Func<RootedFilePath, LSPLineMap> getLineMap)
{
    private readonly bool _isUtf8 = positionEncoding == PositionEncodingKind.UTF8;

    /// <summary>
    /// ToLSPRange converts a range in a SourceFile (or a script read from the file system after declaration
    /// mapping) to an lsproto.Range. If the file is a content-mapped virtual SourceFile, the range is mapped
    /// through the file's span map and the fidelity of that mapping is returned. For normal files, the second
    /// return value is Fidelity.Exact.
    /// </summary>
    public (Range range, Fidelity fidelity) ToLSPRange(Script script, TextRange textRange) => toLSPRange(script, textRange, null);

    /// <summary>
    /// ToLSPRangeForFeature is <see cref="ToLSPRange"/> for an LS feature. For a content-mapped file, it returns
    /// Fidelity.None unless the entire virtual range is covered by contiguous segments that participate in
    /// feature; the returned range is still the best-effort mapped range. For normal files, it behaves like
    /// <see cref="ToLSPRange"/>.
    /// </summary>
    public (Range range, Fidelity fidelity) ToLSPRangeForFeature(Script script, TextRange textRange, Feature feature) => toLSPRange(script, textRange, feature);

    private (Range range, Fidelity fidelity) toLSPRange(Script script, TextRange textRange, Feature? feature)
    {
        (script, textRange, Fidelity fidelity) = virtualRangeToOriginal(script, textRange, feature);
        return (new Range(positionToLineAndCharacter(script, textRange.Pos), positionToLineAndCharacter(script, textRange.End)), fidelity);
    }

    /// <summary>
    /// ToLSPPosition converts a position in a SourceFile (or a script read from the file system after
    /// declaration mapping) to an lsproto.Position. Positions in content-mapped files are mapped through
    /// the file's span map; positions in normal files return Fidelity.Exact.
    /// </summary>
    public (Position position, Fidelity fidelity) ToLSPPosition(Script script, int position)
    {
        (script, position, Fidelity fidelity) = virtualPositionToOriginal(script, position, null);
        return (positionToLineAndCharacter(script, position), fidelity);
    }

    /// <summary>
    /// ToLSPPositionForFeature is <see cref="ToLSPPosition"/> for an LS feature. For a content-mapped file, it returns
    /// Fidelity.None when the virtual position is not in a segment that participates in feature; the
    /// returned position is still the best-effort mapped position. For normal files, it behaves like
    /// <see cref="ToLSPPosition"/>.
    /// </summary>
    public (Position position, Fidelity fidelity) ToLSPPositionForFeature(Script script, int position, Feature feature)
    {
        (script, position, Fidelity fidelity) = virtualPositionToOriginal(script, position, feature);
        return (positionToLineAndCharacter(script, position), fidelity);
    }

    /// <summary>
    /// ToLSPLocation converts a range in a SourceFile or script to an lsproto.Location. If the file is a content-mapped
    /// virtual SourceFile, the range is mapped through the file's span map and the fidelity of that mapping is returned.
    /// For normal files, the second return value is Fidelity.Exact. If the file is a supplemental output of a content mapper,
    /// the file's original file name is used for the URI (e.g. App.astro.0.ts -> App.astro).
    /// </summary>
    public (Location location, Fidelity fidelity) ToLSPLocation(Script script, TextRange rng)
    {
        (Range lspRange, Fidelity fidelity) = ToLSPRange(script, rng);
        return (new Location(LsConvUtil.FileNameToDocumentURI(script.OriginalFileName()), lspRange), fidelity);
    }

    /// <summary>
    /// ToLSPLocationForFeature is <see cref="ToLSPLocation"/> for an LS feature. For a content-mapped file, it returns
    /// Fidelity.None when the virtual position is not in a segment that participates in feature; the
    /// returned position is still the best-effort mapped position. For normal files, it behaves like
    /// <see cref="ToLSPLocation"/>.
    /// </summary>
    public (Location location, Fidelity fidelity) ToLSPLocationForFeature(Script script, TextRange rng, Feature feature)
    {
        (Range lspRange, Fidelity fidelity) = ToLSPRangeForFeature(script, rng, feature);
        return (new Location(LsConvUtil.FileNameToDocumentURI(script.OriginalFileName()), lspRange), fidelity);
    }

    /// <summary>
    /// FromLSPRange converts an lsproto.Range to offsets in one Script. For a content-mapped script, results
    /// include each virtual projection covered by segments that participate in feature; it returns no
    /// results when no projection qualifies. Normal scripts return one exact span.
    /// </summary>
    public MappedSpan<T>[] FromLSPRange<T>(T script, Range textRange, Feature feature) where T : Script =>
        lspRangeToVirtualForScripts([script], textRange, feature);

    /// <summary>
    /// FromLSPRangeForSourceFile converts an lsproto.Range to offsets in a SourceFile. When the file has
    /// supplemental content-mapper outputs, results include every qualifying virtual projection across the
    /// canonical and supplemental files. Projections not participating in feature are omitted.
    /// </summary>
    public MappedSpan<SourceFile>[] FromLSPRangeForSourceFile(SourceFile file, Range textRange, Feature feature) =>
        lspRangeToVirtualForScripts(sourceFileProjections(file), textRange, feature);

    /// <summary>
    /// FromLSPRangeIntersectingForSourceFile projects every feature-enabled intersection with textRange
    /// across the canonical and supplemental virtual files. Unlike FromLSPRangeForSourceFile, the original
    /// range endpoints need not be mapped. This is intended for read-only range requests such as semantic
    /// tokens and inlay hints, where an editor commonly asks for a viewport spanning host markup:
    /// <code>
    /// original: &lt;template>...&lt;/template>&lt;script>const x = 1&lt;/script>&lt;style>...&lt;/style>
    ///           [---------------- requested viewport ---------------------------------)
    ///                                           [----------) mapped script
    /// </code>
    /// The result contains the script intersection even though both viewport endpoints are outside it.
    /// </summary>
    public MappedSpan<SourceFile>[] FromLSPRangeIntersectingForSourceFile(SourceFile file, Range textRange, Feature feature)
    {
        SourceFile[] files = sourceFileProjections(file);
        var result = new List<MappedSpan<SourceFile>>(files.Length);
        foreach (SourceFile script in files)
        {
            if (script.SpanMap() is not { } spans)
            {
                result.Add(new(script, lspRangeToTextRange(script, textRange), Fidelity.Exact));
                continue;
            }
            TextRange originalRange = lspRangeToTextRange(new originalTextScript(script.OriginalFileName(), script.OriginalText()), textRange);
            foreach (MappedSpan mapped in spans.OriginalToVirtualIntersectingSpans(originalRange, feature) ?? [])
            {
                result.Add(new(script, mapped.Span, mapped.Fidelity));
            }
        }
        return [.. result];
    }

    private MappedSpan<T>[] lspRangeToVirtualForScripts<T>(ReadOnlySpan<T> scripts, Range textRange, Feature feature) where T : Script
    {
        if (scripts.Length == 1 && scripts[0].SpanMap() is null)
        {
            return [new(scripts[0], lspRangeToTextRange(scripts[0], textRange), Fidelity.Exact)];
        }
        var result = new List<MappedSpan<T>>(scripts.Length);
        foreach (T script in scripts)
        {
            foreach (MappedSpan mapped in lspRangeToVirtual(script, textRange, feature) ?? [])
            {
                result.Add(new(script, mapped.Span, mapped.Fidelity));
            }
        }
        return [.. result];
    }

    private MappedSpan[]? lspRangeToVirtual(Script script, Range textRange, Feature feature)
    {
        if (script.SpanMap() is not { } spans)
        {
            return [new MappedSpan(lspRangeToTextRange(script, textRange), Fidelity.Exact)];
        }
        // A content-mapped script's line map is its original text's, so convert against that text and then map
        // the resulting original range forward into the virtual text.
        return spans.OriginalToVirtualSpans(FromLSPRangeToOriginal(script, textRange), feature);
    }

    /// <summary>
    /// FromLSPPosition converts an lsproto.Position to offsets in one Script. For a content-mapped script,
    /// results include each virtual projection whose segment participates in feature; it returns no results
    /// when no projection qualifies. Normal scripts return one exact position.
    /// </summary>
    public MappedPosition<T>[] FromLSPPosition<T>(T script, Position position, Feature feature) where T : Script =>
        lspPositionToVirtualForScripts([script], position, feature);

    /// <summary>
    /// FromLSPPositionForSourceFile converts an lsproto.Position to offsets in a SourceFile. When the file has
    /// supplemental content-mapper outputs, results include every qualifying virtual projection across the
    /// canonical and supplemental files. Projections not participating in feature are omitted.
    /// </summary>
    public MappedPosition<SourceFile>[] FromLSPPositionForSourceFile(SourceFile file, Position position, Feature feature) =>
        lspPositionToVirtualForScripts(sourceFileProjections(file), position, feature);

    /// <summary>FromLSPRangeToOriginal converts an LSP range in a content-mapped document directly to original-text offsets.</summary>
    public TextRange FromLSPRangeToOriginal(Script script, Range textRange) =>
        lspRangeToTextRange(new originalTextScript(script.OriginalFileName(), script.OriginalText()), textRange);

    private TextRange lspRangeToTextRange(Script script, Range textRange) =>
        new(lineAndCharacterToPosition(script, textRange.Start), lineAndCharacterToPosition(script, textRange.End));

    private static SourceFile[] sourceFileProjections(SourceFile file) => [file, .. file.SupplementalSourceFiles() ?? []];

    private MappedPosition<T>[] lspPositionToVirtualForScripts<T>(ReadOnlySpan<T> scripts, Position position, Feature feature) where T : Script
    {
        if (scripts.Length == 1 && scripts[0].SpanMap() is null)
        {
            return [new(scripts[0], lineAndCharacterToPosition(scripts[0], position), Fidelity.Exact)];
        }
        var result = new List<MappedPosition<T>>(scripts.Length);
        foreach (T script in scripts)
        {
            foreach (MappedPosition mapped in lspPositionToVirtual(script, position, feature) ?? [])
            {
                result.Add(new(script, mapped.Position, mapped.Fidelity));
            }
        }
        return [.. result];
    }

    private MappedPosition[]? lspPositionToVirtual(Script script, Position position, Feature feature)
    {
        if (script.SpanMap() is not { } spans)
        {
            return [new MappedPosition(lineAndCharacterToPosition(script, position), Fidelity.Exact)];
        }
        var original = new originalTextScript(script.OriginalFileName(), script.OriginalText());
        int origOffset = lineAndCharacterToPosition(original, position);
        return spans.OriginalToVirtualPositions(origOffset, feature);
    }

    /// <summary>
    /// virtualRangeToOriginal maps a content mapper's virtual range back to its original text.
    /// A null feature bypasses feature filtering for diagnostics and edits.
    /// </summary>
    private static (Script script, TextRange range, Fidelity fidelity) virtualRangeToOriginal(Script script, TextRange textRange, Feature? feature)
    {
        if (script.SpanMap() is not { } spans)
        {
            return (script, textRange, Fidelity.Exact);
        }
        (TextRange mapped, Fidelity fidelity) = feature is { } f
            ? spans.VirtualToOriginalSpanForFeature(textRange, f)
            : spans.VirtualToOriginalSpan(textRange);
        return (new originalTextScript(script.OriginalFileName(), script.OriginalText()), mapped, fidelity);
    }

    /// <summary>virtualPositionToOriginal is the single-position analog of virtualRangeToOriginal.</summary>
    private static (Script script, int position, Fidelity fidelity) virtualPositionToOriginal(Script script, int position, Feature? feature)
    {
        if (script.SpanMap() is not { } spans)
        {
            return (script, position, Fidelity.Exact);
        }
        (int mapped, Fidelity fidelity) = feature is { } f
            ? spans.VirtualToOriginalPositionForFeature(position, f)
            : spans.VirtualToOriginalPosition(position);
        return (new originalTextScript(script.OriginalFileName(), script.OriginalText()), mapped, fidelity);
    }

    private int lineAndCharacterToPosition(Script script, Position lineAndCharacter)
    {
        // UTF-8/16 0-indexed line and character to UTF-16 offset
        Debug.Assert(script.SpanMap() is null, "raw coordinate conversion requires a non-content-mapped script");

        LSPLineMap lineMap = getLineMap(script.FileName());

        int line = (int)lineAndCharacter.Line;
        int @char = (int)lineAndCharacter.Character;

        string text = script.Text();

        // Clamp line to valid range.
        if (line >= lineMap.LineStarts.Length)
        {
            return text.Length;
        }

        int start = Math.Min(lineMap.LineStarts[line], text.Length);

        // Determine the end of this line (start of next line, or end of text).
        int lineEnd = line + 1 < lineMap.LineStarts.Length ? Math.Min(lineMap.LineStarts[line + 1], text.Length) : text.Length;

        if (lineMap.AsciiOnly)
        {
            // As in Go, the sum wraps around for a character near the largest int, which then means the start of the line.
            return Math.Max(start, Math.Min(start + @char, lineEnd));
        }

        // Neither encoding can point into the middle of a character: such a position means the start of the character.
        if (_isUtf8)
        {
            // UTF16: Go returns the byte in the middle of the character.
            return start + @char < start ? start : start + utf8ToUtf16Length(text.AsSpan(start, lineEnd - start), @char);
        }
        if (@char <= 0)
        {
            return start;
        }
        int pos = @char < lineEnd - start ? start + @char : lineEnd;
        return pos < lineEnd && char.IsSurrogatePair(text[pos - 1], text[pos]) ? pos - 1 : pos;
    }

    /// <summary>The length of the longest prefix of whole characters that takes at most <paramref name="byteCount"/> bytes in UTF-8.</summary>
    private static int utf8ToUtf16Length(ReadOnlySpan<char> line, int byteCount)
    {
        int firstNonAscii = line.IndexOfAnyExceptInRange('\0', '\x7F');
        int length = Math.Min(firstNonAscii < 0 ? line.Length : firstNonAscii, byteCount);
        for (int bytes = length; length < line.Length;)
        {
            int r = CharUtil.CodePointAt(line, length, out int size);
            bytes += r < 0x80 ? 1 : r < 0x800 ? 2 : r < 0x10000 ? 3 : 4; // a lone surrogate is sent as U+FFFD
            if (bytes > byteCount)
            {
                break;
            }
            length += size;
        }
        return length;
    }

    private Position positionToLineAndCharacter(Script script, int position)
    {
        // UTF-16 offset to UTF-8/16 0-indexed line and character
        Debug.Assert(script.SpanMap() is null, "raw coordinate conversion requires a non-content-mapped script");

        string text = script.Text();
        position = Math.Max(0, Math.Min(position, text.Length));

        LSPLineMap lineMap = getLineMap(script.FileName());
        int line = lineMap.ComputeIndexOfLineStart(position);

        // The current line ranges from lineMap.LineStarts[line] (or 0) to lineMap.LineStarts[line+1] (or len(text)).
        int start = lineMap.LineStarts[line];
        int character = position - start;
        if (_isUtf8 && !lineMap.AsciiOnly)
        {
            character = Encoding.UTF8.GetByteCount(text.AsSpan(start, character));
        }
        return new Position((uint)line, (uint)character);
    }

    /// <summary>
    /// originalTextScript presents a content-mapped file's original (untransformed) text as a Script, so that
    /// ranges already mapped into that text convert to the correct line/character positions.
    /// </summary>
    internal sealed class originalTextScript(RootedFilePath fileName, string text) : Script
    {
        public RootedFilePath FileName() => fileName;
        public RootedFilePath OriginalFileName() => fileName;
        public string Text() => text;
        public string OriginalText() => text;
        public SpanMap? SpanMap() => null;
    }
}
