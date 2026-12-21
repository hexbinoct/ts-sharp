// Ported from TypeScript v7.1.2: tsc/internal/spanmap/spanmap.go (MappingError, Validate, VirtualToOriginalSpan,
// VirtualToOriginalPosition, VirtualToOriginalPositionExact, insertionPoint, mapLow, mapHigh, clamp) — the virtual-to-
// original direction the compiler package needs. The original-to-virtual lookups and (un)marshalling remain for the
// content mapper / language service work.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Core;

namespace TsSharp.SpanMapping;

/// <summary>Validation failures of a span map.</summary>
public enum MappingErrorKind
{
    /// <summary>The segments overlap, run backwards, or extend past the end of the virtual text.</summary>
    Overlap = 0,
    /// <summary>A segment's original span lies outside the original text.</summary>
    OutOfBounds = 1,
    /// <summary>A verbatim segment's virtual and original text differ.</summary>
    VerbatimMismatch = 2,
    /// <summary>A segment uses an unsupported mapping kind.</summary>
    Kind = 3,
    /// <summary>A feature annotation contains unsupported flags.</summary>
    Feature = 4,
}

/// <summary>
/// MappingError describes a single span map validation failure (a Go <c>error</c>), including the offsets involved so
/// the mapper's author can locate it.
/// </summary>
public sealed class MappingError : Exception
{
    public MappingErrorKind Kind;
    public int VirtualPos;
    public int OriginalPos;

    public MappingError(MappingErrorKind kind, int virtualPos, int originalPos)
    {
        Kind = kind;
        VirtualPos = virtualPos;
        OriginalPos = originalPos;
    }

    /// <summary>Go: <c>(*MappingError).Error</c>.</summary>
    public override string Message => Kind switch
    {
        MappingErrorKind.Overlap => $"content mapper position mappings overlap or are out of order near virtual offset {VirtualPos}",
        MappingErrorKind.OutOfBounds => $"content mapper position mapping points outside the original content at original offset {OriginalPos}",
        MappingErrorKind.VerbatimMismatch => $"content mapper verbatim mapping does not match the original content at virtual offset {VirtualPos}, original offset {OriginalPos}",
        MappingErrorKind.Kind => $"content mapper position mapping has an invalid kind at virtual offset {VirtualPos}",
        MappingErrorKind.Feature => $"content mapper position mappings have invalid features near original offset {OriginalPos}",
        _ => "content mapper produced an invalid position mapping",
    };
}

public static partial class SpanMapVirtualExtensions
{
    private const Feature featureMask = Feature.All;

    /// <summary>
    /// Validate enforces the content-mapper span map contract against the virtual and original text. It returns the
    /// first violation found, or null if the map is valid.
    /// </summary>
    public static MappingError Validate(this SpanMap m, string @virtual, string original)
    {
        if (m == null)
        {
            return null;
        }
        // UTF16: positions are UTF-16 offsets on both sides.
        int virtualLen = @virtual.Length;
        int origLen = original.Length;
        int previousVirtualEnd = 0;
        for (int i = 0; i < m.segments.Length; i++)
        {
            ref Segment s = ref m.segments[i];
            if (s.VirtualStart < previousVirtualEnd || s.VirtualEnd < s.VirtualStart || s.VirtualEnd > virtualLen)
            {
                return new MappingError(MappingErrorKind.Overlap, s.VirtualStart, 0);
            }
            previousVirtualEnd = s.VirtualEnd;
            if (s.OriginalStart < 0 || s.OriginalEnd < s.OriginalStart || s.OriginalEnd > origLen)
            {
                return new MappingError(MappingErrorKind.OutOfBounds, s.VirtualStart, s.OriginalEnd);
            }
            if (s.Kind != Kind.Verbatim && s.Kind != Kind.Atom && s.Kind != Kind.Alias)
            {
                return new MappingError(MappingErrorKind.Kind, s.VirtualStart, s.OriginalStart);
            }
            if (s.Kind == Kind.Verbatim)
            {
                if (s.VirtualEnd - s.VirtualStart != s.OriginalEnd - s.OriginalStart ||
                    !@virtual.AsSpan(s.VirtualStart, s.VirtualEnd - s.VirtualStart).SequenceEqual(original.AsSpan(s.OriginalStart, s.OriginalEnd - s.OriginalStart)))
                {
                    return new MappingError(MappingErrorKind.VerbatimMismatch, s.VirtualStart, s.OriginalStart);
                }
            }
            if ((s.Features & ~featureMask) != 0)
            {
                return new MappingError(MappingErrorKind.Feature, s.VirtualStart, s.OriginalStart);
            }
        }
        return null;
    }

    /// <summary>
    /// VirtualToOriginalSpan maps a virtual range to an original range, along with the fidelity of the result. A null
    /// SpanMap maps identically.
    /// </summary>
    public static (TextRange range, Fidelity fidelity) VirtualToOriginalSpan(this SpanMap m, TextRange r)
    {
        if (m == null)
        {
            return (r, Fidelity.Exact);
        }
        int virtualStart = r.Pos;
        int virtualEnd = Math.Max(r.End, virtualStart);
        if (virtualStart == virtualEnd)
        {
            var (position, fidelity) = m.VirtualToOriginalPosition(virtualStart);
            return (new TextRange(position, position), fidelity);
        }

        var (startIdx, startIn) = m.segmentIndexAt(virtualStart);
        int endProbe = virtualEnd - 1;
        var (endIdx, endIn) = m.segmentIndexAt(endProbe);

        if (startIdx == endIdx && startIn == endIn)
        {
            if (startIn)
            {
                ref Segment seg = ref m.segments[startIdx];
                if (seg.Kind == Kind.Verbatim)
                {
                    int origStart0 = clamp(seg.OriginalStart + (virtualStart - seg.VirtualStart), seg.OriginalStart, seg.OriginalEnd);
                    int origEnd0 = clamp(seg.OriginalStart + (virtualEnd - seg.VirtualStart), origStart0, seg.OriginalEnd);
                    return (new TextRange(origStart0, origEnd0), Fidelity.Exact);
                }
                return (new TextRange(seg.OriginalStart, seg.OriginalEnd), Fidelity.Atom);
            }
            // Entirely within a single synthesized gap.
            int pos = m.insertionPoint(startIdx);
            return (new TextRange(pos, pos), Fidelity.None);
        }

        int origStart = m.mapLow(virtualStart, startIdx, startIn);
        int origEnd = Math.Max(m.mapHigh(virtualEnd, endIdx, endIn), origStart);
        return (new TextRange(origStart, origEnd), Fidelity.Approximate);
    }

    /// <summary>
    /// VirtualToOriginalPosition maps a single virtual position to the corresponding original position, along with the
    /// fidelity of the result. A null SpanMap maps identically.
    /// </summary>
    public static (int pos, Fidelity fidelity) VirtualToOriginalPosition(this SpanMap m, int pos)
    {
        if (m == null)
        {
            return (pos, Fidelity.Exact);
        }
        var (idx, @in) = m.segmentIndexAt(pos);
        if (!@in)
        {
            return (m.insertionPoint(idx), Fidelity.None);
        }
        ref Segment seg = ref m.segments[idx];
        if (seg.Kind == Kind.Verbatim)
        {
            return (clamp(seg.OriginalStart + (pos - seg.VirtualStart), seg.OriginalStart, seg.OriginalEnd), Fidelity.Exact);
        }
        return (seg.OriginalStart, Fidelity.Atom);
    }

    /// <summary>
    /// VirtualToOriginalPositionExact maps a position only when it is unambiguously in verbatim content. A boundary
    /// touching an atom is rejected because the same virtual position can describe either side.
    /// </summary>
    public static (int pos, bool ok) VirtualToOriginalPositionExact(this SpanMap m, int pos)
    {
        var (mapped, fidelity) = m.VirtualToOriginalPosition(pos);
        if (fidelity != Fidelity.Exact || m == null)
        {
            return (mapped, fidelity == Fidelity.Exact);
        }
        var (index, inside) = m.segmentIndexAt(pos);
        if (!inside || m.segments[index].Kind != Kind.Verbatim)
        {
            return (mapped, false);
        }
        if (index > 0)
        {
            var previous = m.segments[index - 1];
            if (previous.VirtualEnd == pos && (previous.Kind != Kind.Verbatim || previous.OriginalEnd != m.segments[index].OriginalStart))
            {
                return (mapped, false);
            }
        }
        return (mapped, true);
    }

    /// <summary>insertionPoint returns the original offset where synthesized content following segment prev sits.</summary>
    internal static int insertionPoint(this SpanMap m, int prev)
    {
        if (prev < 0)
        {
            return 0;
        }
        return m.segments[prev].OriginalEnd;
    }

    /// <summary>mapLow maps a virtual lower range boundary to original coordinates.</summary>
    internal static int mapLow(this SpanMap m, int pos, int idx, bool @in)
    {
        if (!@in)
        {
            return m.insertionPoint(idx);
        }
        ref Segment seg = ref m.segments[idx];
        if (seg.Kind == Kind.Verbatim)
        {
            return clamp(seg.OriginalStart + (pos - seg.VirtualStart), seg.OriginalStart, seg.OriginalEnd);
        }
        return seg.OriginalStart;
    }

    /// <summary>mapHigh maps a virtual upper range boundary to original coordinates.</summary>
    internal static int mapHigh(this SpanMap m, int pos, int idx, bool @in)
    {
        if (!@in)
        {
            return m.insertionPoint(idx);
        }
        ref Segment seg = ref m.segments[idx];
        if (seg.Kind == Kind.Verbatim)
        {
            return clamp(seg.OriginalStart + (pos - seg.VirtualStart), seg.OriginalStart, seg.OriginalEnd);
        }
        return seg.OriginalEnd;
    }

    private static int clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(v, hi));
}
