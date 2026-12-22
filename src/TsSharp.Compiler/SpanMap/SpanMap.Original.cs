// Ported from TypeScript v7.1.2: tsc/internal/spanmap/spanmap.go (VirtualToOriginalSpanForFeature,
// virtualSpanSupportsFeature, VirtualToOriginalPositionForFeature, OriginalToVirtualPositions, OriginalToVirtualSpans,
// OriginalToVirtualIntersectingSpans, originalStartProjections, originalEndProjections, originalToVirtualSpansInSegments,
// sameOriginalRange, originalIndex, origIndex, segmentsAtOriginalPosition, segmentsEndingAfterPosition,
// collectSegmentsEndingAtOrAfter, segmentGroupsAtOriginalPosition, supportsFeature) and types_generated.go
// (MappedPosition, MappedSpan) — the original-to-virtual direction.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.SpanMapping;

/// <summary>MappedPosition describes the virtual projection of an original position and its mapping fidelity.</summary>
public readonly record struct MappedPosition(int Position, Fidelity Fidelity);

/// <summary>MappedSpan describes the virtual projection of an original range and its mapping fidelity.</summary>
public readonly record struct MappedSpan(TextRange Span, Fidelity Fidelity);

public sealed partial class SpanMap
{
    // Go: origOnce guards lazy construction of the interval index used for original-to-virtual lookups.
    private originalIndex _originalIndex;

    /// <summary>
    /// origIndex builds the immutable original-text interval index on first use. Sorting dominates the O(n) tree
    /// construction, so the first lookup remains O(n log n); later point lookups visit only tree branches that can
    /// contain a match.
    /// </summary>
    internal originalIndex origIndex() => LazyInitializer.EnsureInitialized(ref _originalIndex, () =>
    {
        var sorted = (Segment[])segments.Clone();
        GoSort.SortFunc<Segment>(sorted, static (a, b) =>
        {
            int c = a.OriginalStart - b.OriginalStart;
            if (c != 0)
            {
                return c;
            }
            c = a.OriginalEnd - b.OriginalEnd;
            if (c != 0)
            {
                return c;
            }
            return a.VirtualStart - b.VirtualStart;
        });
        int leafCount = 1;
        while (leafCount < sorted.Length)
        {
            leafCount *= 2;
        }
        var maxEnds = new int[2 * leafCount];
        for (int i = 0; i < sorted.Length; i++)
        {
            maxEnds[leafCount + i] = sorted[i].OriginalEnd;
        }
        for (int i = leafCount - 1; i > 0; i--)
        {
            maxEnds[i] = Math.Max(maxEnds[2 * i], maxEnds[2 * i + 1]);
        }
        return new originalIndex { segments = sorted, leafCount = leafCount, maxEnds = maxEnds };
    });
}

/// <summary>
/// originalIndex stores segments in original-text order and a complete binary tree whose leaves correspond to those
/// segments. Each internal node stores the maximum OriginalEnd below it, allowing point lookups to discard a whole
/// subtree when none of its segments can reach the queried position.
/// </summary>
internal sealed class originalIndex
{
    internal Segment[] segments;
    internal int leafCount;
    internal int[] maxEnds;

    /// <summary>Go: <c>sort.Search(len(i.segments), f)</c>.</summary>
    private int search(Func<Segment, bool> f)
    {
        int lo = 0, hi = segments.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (!f(segments[h]))
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        return lo;
    }

    /// <summary>
    /// segmentsAtOriginalPosition returns every mapping segment containing the original-text position pos. Segment ends
    /// are exclusive; a segment start, including a zero-length segment, is considered contained.
    /// </summary>
    internal (List<Segment> segments, bool ok) segmentsAtOriginalPosition(int pos)
    {
        // Query intervals that contain pos strictly before their exclusive end. Segments starting exactly at pos
        // are appended separately so zero-length segments are included without preventing maxEnd <= pos pruning.
        int start = search(s => s.OriginalStart >= pos);
        List<Segment> results = segmentsEndingAfterPosition(start, pos);
        int end = search(s => s.OriginalStart > pos);
        results.AddRange(segments.AsSpan(start, end - start));
        return (results, results.Count > 0);
    }

    /// <summary>segmentsEndingAfterPosition returns segments among [0, limit) whose OriginalEnd is greater than pos.</summary>
    internal List<Segment> segmentsEndingAfterPosition(int limit, int pos)
    {
        var results = new List<Segment>();
        collectSegmentsEndingAtOrAfter(1, 0, leafCount, limit, pos, false, results);
        return results;
    }

    /// <summary>
    /// collectSegmentsEndingAtOrAfter walks the flat max-end tree left-to-right, preserving original-text order. Nodes
    /// beyond limit or whose maximum end cannot reach pos are discarded without visiting their leaves.
    /// </summary>
    internal void collectSegmentsEndingAtOrAfter(int node, int start, int end, int limit, int pos, bool includeEnd, List<Segment> results)
    {
        if (start >= limit || maxEnds[node] < pos || !includeEnd && maxEnds[node] == pos)
        {
            return;
        }
        if (end - start == 1)
        {
            results.Add(segments[start]);
            return;
        }
        int middle = start + (end - start) / 2;
        collectSegmentsEndingAtOrAfter(2 * node, start, middle, limit, pos, includeEnd, results);
        collectSegmentsEndingAtOrAfter(2 * node + 1, middle, end, limit, pos, includeEnd, results);
    }

    internal struct segmentGroupAtOriginalPosition
    {
        internal Segment[] segments;
        internal bool atEnd;
    }

    /// <summary>
    /// segmentGroupsAtOriginalPosition returns every group of equal-range mapping segments containing or touching the
    /// original-text position pos. Segment ends are included for point mapping. At a shared boundary, segments ending at
    /// pos and segments starting there form separate groups.
    /// </summary>
    internal List<segmentGroupAtOriginalPosition> segmentGroupsAtOriginalPosition(int pos)
    {
        int limit = search(s => s.OriginalStart > pos);
        var found = new List<Segment>();
        collectSegmentsEndingAtOrAfter(1, 0, leafCount, limit, pos, true, found);
        var groups = new List<segmentGroupAtOriginalPosition>();
        for (int start = 0; start < found.Count;)
        {
            int end = start + 1;
            while (end < found.Count && SpanMapExtensions.sameOriginalRange(found[start], found[end]))
            {
                end++;
            }
            Segment segment = found[start];
            if (pos <= segment.OriginalEnd)
            {
                groups.Add(new segmentGroupAtOriginalPosition
                {
                    segments = found.GetRange(start, end - start).ToArray(),
                    atEnd = pos == segment.OriginalEnd && pos != segment.OriginalStart,
                });
            }
            start = end;
        }
        return groups;
    }
}

public static partial class SpanMapExtensions
{
    /// <summary>
    /// VirtualToOriginalSpanForFeature maps r only when every virtual position in the non-empty range is covered by
    /// contiguous segments participating in feature. A zero-length range requires its containing segment to participate.
    /// Diagnostics and edit write-back intentionally use VirtualToOriginalSpan instead.
    /// </summary>
    public static (TextRange range, Fidelity fidelity) VirtualToOriginalSpanForFeature(this SpanMap m, TextRange r, Feature feature)
    {
        var (mapped, fidelity) = m.VirtualToOriginalSpan(r);
        if (m == null || m.virtualSpanSupportsFeature(r, feature))
        {
            return (mapped, fidelity);
        }
        return (mapped, Fidelity.None);
    }

    internal static bool virtualSpanSupportsFeature(this SpanMap m, TextRange r, Feature feature)
    {
        int start = r.Pos;
        int end = Math.Max(r.End, start);
        if (start == end)
        {
            var (idx, isInside) = m.segmentIndexAt(start);
            return isInside && supportsFeature(m.segments[idx], feature);
        }
        var (index, inside) = m.segmentIndexAt(start);
        if (!inside)
        {
            return false;
        }
        int coveredThrough = start;
        while (index < m.segments.Length && coveredThrough < end)
        {
            Segment segment = m.segments[index];
            if (segment.VirtualStart > coveredThrough || segment.VirtualEnd <= coveredThrough || !supportsFeature(segment, feature))
            {
                return false;
            }
            coveredThrough = segment.VirtualEnd;
            index++;
        }
        return coveredThrough >= end;
    }

    /// <summary>
    /// VirtualToOriginalPositionForFeature maps pos only when its virtual segment participates in feature. Diagnostics
    /// and edit write-back intentionally use VirtualToOriginalPosition instead.
    /// </summary>
    public static (int pos, Fidelity fidelity) VirtualToOriginalPositionForFeature(this SpanMap m, int pos, Feature feature)
    {
        var (mapped, fidelity) = m.VirtualToOriginalPosition(pos);
        if (m == null)
        {
            return (mapped, fidelity);
        }
        var (index, inside) = m.segmentIndexAt(pos);
        if (!inside || !supportsFeature(m.segments[index], feature))
        {
            return (mapped, Fidelity.None);
        }
        return (mapped, fidelity);
    }

    /// <summary>
    /// OriginalToVirtualPositions returns every virtual projection of an original position whose segment participates in
    /// feature. Segment ends are inclusive for point mapping, so a position shared by adjacent original spans returns
    /// projections from both sides. Results are ordered by virtual position. It returns no results for an uncovered
    /// position or when all touching segments reject feature. A null SpanMap maps identically.
    /// </summary>
    public static MappedPosition[] OriginalToVirtualPositions(this SpanMap m, int pos, Feature feature)
    {
        if (m == null)
        {
            return [new MappedPosition(pos, Fidelity.Exact)];
        }
        var groups = m.origIndex().segmentGroupsAtOriginalPosition(pos);
        if (groups.Count == 0)
        {
            return null;
        }
        List<MappedPosition> results = null;
        foreach (var group in groups)
        {
            foreach (Segment segment in group.segments)
            {
                if (!supportsFeature(segment, feature))
                {
                    continue;
                }
                MappedPosition mapped;
                if (segment.Kind == Kind.Verbatim)
                {
                    mapped = new MappedPosition(clampPos(segment.VirtualStart + (pos - segment.OriginalStart), segment.VirtualStart, segment.VirtualEnd), Fidelity.Exact);
                }
                else if (group.atEnd)
                {
                    mapped = new MappedPosition(segment.VirtualEnd, Fidelity.Atom);
                }
                else
                {
                    mapped = new MappedPosition(segment.VirtualStart, Fidelity.Atom);
                }
                results ??= [];
                if (!results.Contains(mapped))
                {
                    results.Add(mapped);
                }
            }
        }
        if (results == null)
        {
            return null;
        }
        MappedPosition[] sorted = results.ToArray();
        GoSort.SortFunc<MappedPosition>(sorted, static (a, b) => a.Position - b.Position);
        return sorted;
    }

    /// <summary>
    /// OriginalToVirtualSpans returns every feature-compatible virtual projection of an original range. A range contained
    /// by one or more segments produces one exact or atom result per matching segment. A range that starts in one group
    /// and ends in another can have several possible virtual ranges; the smallest range around each possible location is
    /// chosen, with approximate fidelity. If either boundary is uncovered or disabled for feature, there are no results.
    /// A null SpanMap maps identically.
    /// </summary>
    public static MappedSpan[] OriginalToVirtualSpans(this SpanMap m, TextRange r, Feature feature)
    {
        if (m == null)
        {
            return [new MappedSpan(r, Fidelity.Exact)];
        }
        int start = r.Pos;
        int end = Math.Max(r.End, start);
        if (start == end)
        {
            MappedPosition[] positions = m.OriginalToVirtualPositions(start, feature);
            if (positions == null)
            {
                return null;
            }
            var mappedSpans = new MappedSpan[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                mappedSpans[i] = new MappedSpan(CoreUtil.NewTextRange(positions[i].Position, positions[i].Position), positions[i].Fidelity);
            }
            return mappedSpans;
        }
        int lastCharacter = end - 1;
        originalIndex index = m.origIndex();
        var (startSegments, startInside) = index.segmentsAtOriginalPosition(start);
        var (endSegments, endInside) = index.segmentsAtOriginalPosition(lastCharacter);
        if (!startInside || !endInside)
        {
            return null;
        }
        var containing = new List<Segment>();
        foreach (Segment segment in startSegments)
        {
            if (end <= segment.OriginalEnd)
            {
                containing.Add(segment);
            }
        }
        if (containing.Count > 0)
        {
            MappedSpan[] contained = originalToVirtualSpansInSegments(containing, start, end, feature);
            if (contained.Length > 0)
            {
                GoSort.SortFunc<MappedSpan>(contained, static (a, b) => a.Span.Pos - b.Span.Pos);
                return contained;
            }
        }
        int[] starts = originalStartProjections(startSegments, start, feature);
        int[] ends = originalEndProjections(endSegments, end, feature);
        if (starts.Length == 0 || ends.Length == 0)
        {
            return null;
        }
        GoSort.SortFunc<int>(starts, static (a, b) => a.CompareTo(b));
        GoSort.SortFunc<int>(ends, static (a, b) => a.CompareTo(b));
        var results = new List<MappedSpan>(Math.Min(starts.Length, ends.Length));
        for (int i = 0; i < starts.Length; i++)
        {
            int virtualStart = starts[i];
            // Go: slices.BinarySearch(ends, virtualStart) — the first index with ends[index] >= virtualStart.
            int endIndex = lowerBound(ends, virtualStart);
            if (endIndex == ends.Length || i + 1 < starts.Length && starts[i + 1] <= ends[endIndex])
            {
                continue;
            }
            results.Add(new MappedSpan(CoreUtil.NewTextRange(virtualStart, ends[endIndex]), Fidelity.Approximate));
        }
        return results.ToArray();
    }

    private static int lowerBound(int[] values, int target)
    {
        int lo = 0, hi = values.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (values[h] < target)
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        return lo;
    }

    /// <summary>
    /// OriginalToVirtualIntersectingSpans maps every feature-enabled segment intersection with r. Unlike
    /// OriginalToVirtualSpans, uncovered range endpoints do not suppress covered interior segments.
    /// </summary>
    public static MappedSpan[] OriginalToVirtualIntersectingSpans(this SpanMap m, TextRange r, Feature feature)
    {
        if (m == null)
        {
            return [new MappedSpan(r, Fidelity.Exact)];
        }
        if (r.Pos == r.End)
        {
            return m.OriginalToVirtualSpans(r, feature);
        }
        var results = new List<MappedSpan>();
        foreach (Segment segment in m.segments)
        {
            if (!supportsFeature(segment, feature))
            {
                continue;
            }
            int start = Math.Max(r.Pos, segment.OriginalStart);
            int end = Math.Min(r.End, segment.OriginalEnd);
            if (start >= end)
            {
                continue;
            }
            if (segment.Kind == Kind.Verbatim)
            {
                results.Add(new MappedSpan(
                    CoreUtil.NewTextRange(segment.VirtualStart + (start - segment.OriginalStart), segment.VirtualStart + (end - segment.OriginalStart)),
                    Fidelity.Exact));
            }
            else
            {
                results.Add(new MappedSpan(CoreUtil.NewTextRange(segment.VirtualStart, segment.VirtualEnd), Fidelity.Atom));
            }
        }
        return results.ToArray();
    }

    /// <summary>
    /// originalStartProjections maps the inclusive start of an original range through every matching segment. Verbatim
    /// segments preserve the offset within the segment; atoms map to their virtual start.
    /// </summary>
    internal static int[] originalStartProjections(List<Segment> segments, int start, Feature feature)
    {
        var results = new List<int>(segments.Count);
        foreach (Segment segment in segments)
        {
            if (!supportsFeature(segment, feature))
            {
                continue;
            }
            if (segment.Kind == Kind.Verbatim)
            {
                results.Add(clampPos(segment.VirtualStart + (start - segment.OriginalStart), segment.VirtualStart, segment.VirtualEnd));
            }
            else
            {
                results.Add(segment.VirtualStart);
            }
        }
        return results.ToArray();
    }

    /// <summary>
    /// originalEndProjections maps the exclusive end of an original range through every matching segment. The caller
    /// uses end-1 to find the segment containing the final character, while this helper maps the end boundary itself.
    /// Verbatim segments preserve that boundary; atoms map to their virtual end.
    /// </summary>
    internal static int[] originalEndProjections(List<Segment> segments, int end, Feature feature)
    {
        var results = new List<int>(segments.Count);
        foreach (Segment segment in segments)
        {
            if (!supportsFeature(segment, feature))
            {
                continue;
            }
            if (segment.Kind == Kind.Verbatim)
            {
                results.Add(clampPos(segment.VirtualStart + (end - segment.OriginalStart), segment.VirtualStart, segment.VirtualEnd));
            }
            else
            {
                results.Add(segment.VirtualEnd);
            }
        }
        return results.ToArray();
    }

    /// <summary>originalToVirtualSpansInSegments maps a range fully contained by each segment.</summary>
    internal static MappedSpan[] originalToVirtualSpansInSegments(List<Segment> segments, int start, int end, Feature feature)
    {
        var results = new List<MappedSpan>(segments.Count);
        foreach (Segment segment in segments)
        {
            if (!supportsFeature(segment, feature))
            {
                continue;
            }
            if (segment.Kind == Kind.Verbatim)
            {
                int virtualStart = clampPos(segment.VirtualStart + (start - segment.OriginalStart), segment.VirtualStart, segment.VirtualEnd);
                int virtualEnd = clampPos(segment.VirtualStart + (end - segment.OriginalStart), virtualStart, segment.VirtualEnd);
                results.Add(new MappedSpan(CoreUtil.NewTextRange(virtualStart, virtualEnd), Fidelity.Exact));
            }
            else
            {
                results.Add(new MappedSpan(CoreUtil.NewTextRange(segment.VirtualStart, segment.VirtualEnd), Fidelity.Atom));
            }
        }
        return results.ToArray();
    }

    /// <summary>sameOriginalRange reports whether two segments belong to the same duplicate group.</summary>
    internal static bool sameOriginalRange(Segment left, Segment right) =>
        left.OriginalStart == right.OriginalStart && left.OriginalEnd == right.OriginalEnd;

    /// <summary>supportsFeature reports whether segment participates in feature.</summary>
    internal static bool supportsFeature(Segment segment, Feature feature) => (segment.Features & feature) != 0;

    /// <summary>Go: <c>clamp</c> — confines v to the inclusive interval [lo, hi].</summary>
    private static int clampPos(int v, int lo, int hi) => Math.Max(lo, Math.Min(v, hi));
}
