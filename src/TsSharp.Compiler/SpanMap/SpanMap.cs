// Ported from TypeScript v7.1.2: tsc/internal/spanmap/spanmap.go and types_generated.go — PARTIAL.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Only what the ast package needs is ported (the types, New, Segments, AliasForVirtualSpan, segmentIndexAt).
// Content mappers are not ported yet; the remaining SpanMap methods (Validate, VirtualToOriginal*, OriginalToVirtual*,
// Unmarshal/FromTuples/Marshal) belong to that later work.
//
// Namespace: TsSharp.SpanMapping (not TsSharp.SpanMap, which would collide with the class name inside TsSharp.*).
// Its `Kind` enum collides with TsSharp.Ast.Kind, so do not import both namespaces in one file.
#nullable disable
using System;
using TsSharp.Core;

namespace TsSharp.SpanMapping;

/// <summary>Kind describes the relationship between positions in a virtual span and its original span.</summary>
public enum Kind
{
    /// <summary>The length-preserving segment whose interior positions map one-to-one.</summary>
    Verbatim = 0,
    /// <summary>The segment mapped as a whole; interior positions clamp to its endpoints.</summary>
    Atom = 1,
    /// <summary>The atom geometry whose virtual and original texts name the same logical entity.</summary>
    Alias = 2,
}

/// <summary>Fidelity describes the faithfulness of a mapped span to the original.</summary>
public enum Fidelity
{
    Exact = 0,
    Atom = 1,
    Approximate = 2,
    None = 3,
}

/// <summary>Language-service feature bitmask.</summary>
[Flags]
public enum Feature
{
    Hover = 1,
    SignatureHelp = 2,
    Completion = 4,
    Definition = 8,
    TypeDefinition = 16,
    Implementation = 32,
    References = 64,
    DocumentHighlights = 128,
    Rename = 256,
    CallHierarchy = 512,
    CodeActions = 1024,
    Formatting = 2048,
    InlayHints = 4096,
    SemanticTokens = 8192,
    FoldingRanges = 16384,
    SelectionRanges = 32768,
    LinkedEditing = 65536,
    AutoInsert = 131072,
    DocumentSymbols = 262144,
    CodeLens = 524288,
    None = 0,
    All = 1048575,
}

/// <summary>
/// Segment describes the mapping from a half-open virtual range to a half-open original range. Features controls
/// language-service participation; diagnostics and exact edit mapping deliberately bypass it.
/// </summary>
public struct Segment
{
    public int VirtualStart;
    public int VirtualEnd;
    public int OriginalStart;
    public int OriginalEnd;
    public Kind Kind;
    public Feature Features;
}

/// <summary>
/// SpanMap is a sparse, ordered set of segments over a content mapper's virtual text. Segments do not need to cover
/// the whole text: any virtual position not inside a segment is synthesized (it has no original counterpart).
/// The nil-receiver-safe Go methods are extension methods in <see cref="SpanMapExtensions"/>.
/// </summary>
public sealed partial class SpanMap
{
    internal Segment[] segments = [];

    /// <summary>
    /// segmentIndexAt returns the index of the segment containing pos and true, or, when pos lies in a gap, the index of
    /// the segment immediately before pos (-1 if none) and false.
    /// </summary>
    internal (int index, bool inside) segmentIndexAt(int pos)
    {
        // Go: slices.BinarySearchFunc by VirtualStart
        int lo = 0, hi = segments.Length;
        while (lo < hi)
        {
            var mid = (int)((uint)(lo + hi) >> 1);
            if (segments[mid].VirtualStart - pos < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo < segments.Length && segments[lo].VirtualStart == pos)
        {
            return (lo, true);
        }
        var prev = lo - 1;
        if (prev >= 0 && (pos < segments[prev].VirtualEnd || prev == segments.Length - 1 && pos == segments[prev].VirtualEnd))
        {
            return (prev, true);
        }
        return (prev, false);
    }
}

public static partial class SpanMapExtensions
{
    /// <summary>Segments returns the map's segments ordered by virtual start.</summary>
    public static Segment[] Segments(this SpanMap m) => m == null ? null : (Segment[])m.segments.Clone();

    /// <summary>
    /// AliasForVirtualSpan returns the alias segment exactly covering r. Partial overlap does not qualify: diagnostic
    /// text may be substituted only when the diagnostic identifies the complete virtual alias.
    /// </summary>
    public static (Segment segment, bool ok) AliasForVirtualSpan(this SpanMap m, TextRange r)
    {
        if (m == null)
        {
            return (default, false);
        }
        var (index, inside) = m.segmentIndexAt(r.Pos);
        if (!inside)
        {
            return (default, false);
        }
        var segment = m.segments[index];
        return (segment, segment.Kind == Kind.Alias && r.Pos == segment.VirtualStart && r.End == segment.VirtualEnd);
    }

    public static bool IsExact(this Fidelity f) => f == Fidelity.Exact;

    public static bool IsSingleSegment(this Fidelity f) => f == Fidelity.Exact || f == Fidelity.Atom;

    public static bool IsNone(this Fidelity f) => f == Fidelity.None;
}

public static partial class SpanMapUtil
{
    /// <summary>New builds a SpanMap from segments, sorted by virtual start.</summary>
    public static SpanMap New(Segment[] segments)
    {
        var sorted = segments == null ? [] : (Segment[])segments.Clone();
        GoSort.SortFunc<Segment>(sorted, static (a, b) => a.VirtualStart - b.VirtualStart);
        return new SpanMap { segments = sorted };
    }
}
