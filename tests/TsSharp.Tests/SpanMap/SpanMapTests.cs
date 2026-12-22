// Ported from TypeScript v7.1.2: tsc/internal/spanmap/spanmap_test.go (BenchmarkOriginalToVirtualPositionNearEnd is a
// benchmark, not ported).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;
using TsSharp.SpanMapping;
using Xunit;

namespace TsSharp.Tests.SpanMapping;

public sealed class SpanMapTests
{
    private static Segment S(int vs, int ve, int os, int oe, Kind kind, Feature features = Feature.None) =>
        new() { VirtualStart = vs, VirtualEnd = ve, OriginalStart = os, OriginalEnd = oe, Kind = kind, Features = features };

    private static TextRange R(int pos, int end) => CoreUtil.NewTextRange(pos, end);

    [Fact]
    public void TestVirtualToOriginalSpanVerbatim()
    {
        // Virtual [0,10) is a verbatim copy of original [100,110).
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All)]);
        var (got, fidelity) = m.VirtualToOriginalSpan(R(3, 7));
        Assert.Equal(103, got.Pos);
        Assert.Equal(107, got.End);
        Assert.Equal(Fidelity.Exact, fidelity);
    }

    [Fact]
    public void TestVirtualToOriginalSpanAtom()
    {
        // Virtual [0,3) is a synthesized gap; [3,14) ("MyComponent") is an atom of the original [60,71).
        SpanMap m = SpanMapUtil.New([S(3, 14, 60, 71, Kind.Atom, Feature.All)]);
        // A span inside the atom maps to the whole atom span.
        var (got, fidelity) = m.VirtualToOriginalSpan(R(5, 9));
        Assert.Equal(60, got.Pos);
        Assert.Equal(71, got.End);
        Assert.Equal(Fidelity.Atom, fidelity);
    }

    [Fact]
    public void TestVirtualAlias()
    {
        SpanMap m = SpanMapUtil.New([S(3, 6, 10, 11, Kind.Alias, Feature.All)]);
        var (got, fidelity) = m.VirtualToOriginalSpan(R(3, 6));
        Assert.Equal(R(10, 11), got);
        Assert.Equal(Fidelity.Atom, fidelity);
        var (alias, ok) = m.AliasForVirtualSpan(R(3, 6));
        Assert.True(ok);
        Assert.Equal(Kind.Alias, alias.Kind);
        var (_, partial) = m.AliasForVirtualSpan(R(4, 6));
        Assert.False(partial);

        var (data, err) = m.Marshal();
        Assert.Null(err);
        var (decoded, decodeErr) = SpanMapUtil.Unmarshal(data);
        Assert.Null(decodeErr);
        Assert.Equal(Kind.Alias, decoded.Segments()[0].Kind);
    }

    [Fact]
    public void TestVirtualToOriginalSpanSynthesizedGap()
    {
        // A gap between two verbatim segments is synthesized: it maps to the insertion point (the preceding segment's
        // original end) with no fidelity.
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All), S(20, 30, 200, 210, Kind.Verbatim, Feature.All)]);
        var (got, fidelity) = m.VirtualToOriginalSpan(R(12, 15));
        Assert.Equal(110, got.Pos);
        Assert.Equal(110, got.End);
        Assert.Equal(Fidelity.None, fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualIntersectingSpansAllowsUncoveredEndpoints()
    {
        SpanMap m = SpanMapUtil.New([S(10, 20, 100, 110, Kind.Verbatim, Feature.SemanticTokens | Feature.InlayHints)]);
        foreach (Feature feature in new[] { Feature.SemanticTokens, Feature.InlayHints })
        {
            MappedSpan[] got = m.OriginalToVirtualIntersectingSpans(R(90, 120), feature);
            Assert.Single(got);
            Assert.Equal(R(10, 20), got[0].Span);
            Assert.Equal(Fidelity.Exact, got[0].Fidelity);
        }
    }

    [Fact]
    public void TestVirtualToOriginalSpanEmptyIsSynthesized()
    {
        // An empty map describes fully synthesized output: everything maps to the start with no fidelity.
        SpanMap m = SpanMapUtil.New(null);
        var (got, fidelity) = m.VirtualToOriginalSpan(R(5, 10));
        Assert.Equal(0, got.Pos);
        Assert.Equal(0, got.End);
        Assert.Equal(Fidelity.None, fidelity);
    }

    [Fact]
    public void TestVirtualToOriginalSpanCrossingSegments()
    {
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim), S(10, 20, 200, 210, Kind.Verbatim)]);
        var (got, fidelity) = m.VirtualToOriginalSpan(R(5, 15));
        Assert.Equal(105, got.Pos);
        Assert.Equal(205, got.End);
        Assert.Equal(Fidelity.Approximate, fidelity);
    }

    [Fact]
    public void TestVirtualToOriginalSpanNilIdentity()
    {
        SpanMap m = null;
        var (got, fidelity) = m.VirtualToOriginalSpan(R(3, 7));
        Assert.Equal(3, got.Pos);
        Assert.Equal(7, got.End);
        Assert.Equal(Fidelity.Exact, fidelity);
    }

    [Theory]
    [InlineData("verbatim interpolates", 3, 103, Fidelity.Exact)]
    [InlineData("atom maps to its start", 25, 200, Fidelity.Atom)]
    [InlineData("gap maps to insertion point", 15, 110, Fidelity.None)]
    public void TestVirtualToOriginalPosition(string name, int pos, int want, Fidelity wantFidelity)
    {
        _ = name;
        // Virtual [0,10) is a verbatim copy of original [100,110); [10,20) is an atom of original [200,210).
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All), S(20, 30, 200, 210, Kind.Atom, Feature.All)]);
        var (got, fidelity) = m.VirtualToOriginalPosition(pos);
        Assert.Equal(want, got);
        Assert.Equal(wantFidelity, fidelity);
        // VirtualToOriginalPosition must agree with VirtualToOriginalSpan on a zero-length range.
        var (span, spanFidelity) = m.VirtualToOriginalSpan(R(pos, pos));
        Assert.Equal(got, span.Pos);
        Assert.Equal(fidelity, spanFidelity);
    }

    [Fact]
    public void TestVirtualToOriginalPositionExact()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 10, 100, 110, Kind.Verbatim, Feature.All),
            S(10, 20, 110, 120, Kind.Atom, Feature.All),
            S(20, 30, 120, 130, Kind.Verbatim, Feature.All),
        ]);
        foreach (var (pos, want, ok) in new[] { (5, 105, true), (10, 110, false), (15, 110, false), (20, 120, false), (25, 125, true) })
        {
            var (got, gotOk) = m.VirtualToOriginalPositionExact(pos);
            Assert.Equal(want, got);
            Assert.Equal(ok, gotOk);
        }
    }

    [Fact]
    public void TestVirtualToOriginalPositionExactRejectsDiscontinuousBoundary()
    {
        SpanMap m = SpanMapUtil.New([S(0, 10, 0, 10, Kind.Verbatim), S(10, 20, 100, 110, Kind.Verbatim)]);
        var (mapped, ok) = m.VirtualToOriginalPositionExact(10);
        Assert.Equal(100, mapped);
        Assert.False(ok);
    }

    [Theory]
    [InlineData("before gap", 110)]
    [InlineData("final", 210)]
    public void TestZeroLengthSpansAtSegmentEnds(string name, int originalEnd)
    {
        _ = name;
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.Hover), S(20, 30, 200, 210, Kind.Verbatim, Feature.Hover)]);

        var (position, fidelity) = m.VirtualToOriginalPosition(30);
        Assert.Equal(210, position);
        Assert.Equal(Fidelity.Exact, fidelity);
        var (virtualSpan, spanFidelity) = m.VirtualToOriginalSpan(R(30, 30));
        Assert.Equal(R(210, 210), virtualSpan);
        Assert.Equal(Fidelity.Exact, spanFidelity);

        MappedPosition[] positions = m.OriginalToVirtualPositions(originalEnd, Feature.Hover);
        MappedSpan[] spans = m.OriginalToVirtualSpans(R(originalEnd, originalEnd), Feature.Hover);
        Assert.Single(positions);
        Assert.Single(spans);
        Assert.Equal(R(positions[0].Position, positions[0].Position), spans[0].Span);
        Assert.Equal(positions[0].Fidelity, spans[0].Fidelity);
    }

    [Fact]
    public void TestMapPositionNilIdentity()
    {
        SpanMap m = null;
        var (got, fidelity) = m.VirtualToOriginalPosition(7);
        Assert.Equal(7, got);
        Assert.Equal(Fidelity.Exact, fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualSpanVerbatim()
    {
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All)]);
        MappedSpan[] results = m.OriginalToVirtualSpans(R(103, 107), Feature.All);
        Assert.Single(results);
        Assert.Equal(3, results[0].Span.Pos);
        Assert.Equal(7, results[0].Span.End);
        Assert.Equal(Fidelity.Exact, results[0].Fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualSpanAtom()
    {
        SpanMap m = SpanMapUtil.New([S(3, 14, 60, 71, Kind.Atom, Feature.All)]);
        // A span inside the original atom maps to the whole virtual span.
        MappedSpan[] results = m.OriginalToVirtualSpans(R(63, 67), Feature.All);
        Assert.Single(results);
        Assert.Equal(3, results[0].Span.Pos);
        Assert.Equal(14, results[0].Span.End);
        Assert.Equal(Fidelity.Atom, results[0].Fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualSpanGap()
    {
        // An original range with no covering segment has no virtual counterpart.
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All), S(20, 30, 200, 210, Kind.Verbatim, Feature.All)]);
        Assert.Equal(0, m.OriginalToVirtualSpans(R(150, 160), Feature.All)?.Length ?? 0);
    }

    [Fact]
    public void TestOriginalToVirtualSpanNilIdentity()
    {
        SpanMap m = null;
        MappedSpan[] results = m.OriginalToVirtualSpans(R(3, 7), Feature.All);
        Assert.Single(results);
        Assert.Equal(3, results[0].Span.Pos);
        Assert.Equal(7, results[0].Span.End);
        Assert.Equal(Fidelity.Exact, results[0].Fidelity);
    }

    [Theory]
    [InlineData("verbatim interpolates", 103, 3, Fidelity.Exact)]
    [InlineData("atom maps to its start", 205, 20, Fidelity.Atom)]
    [InlineData("gap has no projection", 150, 0, Fidelity.None)]
    public void TestOriginalToVirtualPositions(string name, int pos, int want, Fidelity wantFidelity)
    {
        _ = name;
        // Original [100,110) is a verbatim copy of virtual [0,10); [200,210) is an atom of virtual [20,30).
        SpanMap m = SpanMapUtil.New([S(0, 10, 100, 110, Kind.Verbatim, Feature.All), S(20, 30, 200, 210, Kind.Atom, Feature.All)]);
        MappedPosition[] positions = m.OriginalToVirtualPositions(pos, Feature.All);
        MappedSpan[] spans = m.OriginalToVirtualSpans(R(pos, pos), Feature.All);
        if (wantFidelity.IsNone())
        {
            Assert.Equal(0, positions?.Length ?? 0);
            Assert.Equal(0, spans?.Length ?? 0);
            return;
        }
        Assert.Single(positions);
        Assert.Equal(want, positions[0].Position);
        Assert.Equal(wantFidelity, positions[0].Fidelity);
        Assert.Single(spans);
        Assert.Equal(want, spans[0].Span.Pos);
        Assert.Equal(wantFidelity, spans[0].Fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualPositionsAtEndpoint()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(2, 5, 10, 13, Kind.Verbatim, Feature.Completion),
            S(8, 11, 13, 16, Kind.Verbatim, Feature.Completion),
            S(20, 23, 30, 35, Kind.Atom, Feature.Completion),
        ]);
        Assert.Equal([new MappedPosition(5, Fidelity.Exact), new MappedPosition(8, Fidelity.Exact)], m.OriginalToVirtualPositions(13, Feature.Completion));
        Assert.Equal([new MappedPosition(23, Fidelity.Atom)], m.OriginalToVirtualPositions(35, Feature.Completion));

        SpanMap filtered = SpanMapUtil.New([S(20, 23, 10, 13, Kind.Verbatim, Feature.Hover), S(2, 5, 13, 16, Kind.Verbatim, Feature.Completion)]);
        Assert.Equal([new MappedPosition(2, Fidelity.Exact), new MappedPosition(23, Fidelity.Exact)], filtered.OriginalToVirtualPositions(13, Feature.All));
        Assert.Equal([new MappedPosition(2, Fidelity.Exact)], filtered.OriginalToVirtualPositions(13, Feature.Completion));
    }

    [Fact]
    public void TestOriginalToVirtualDuplicateGroup()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 3, 10, 13, Kind.Verbatim, Feature.Definition),
            S(10, 13, 10, 13, Kind.Verbatim, Feature.Hover),
            S(20, 25, 10, 13, Kind.Atom, Feature.Definition),
        ]);

        MappedPosition[] semantic = m.OriginalToVirtualPositions(11, Feature.Hover);
        Assert.Single(semantic);
        Assert.Equal(11, semantic[0].Position);
        Assert.Equal(Fidelity.Exact, semantic[0].Fidelity);

        MappedPosition[] navigation = m.OriginalToVirtualPositions(11, Feature.Definition);
        Assert.Equal(2, navigation.Length);
        Assert.Equal(new MappedPosition(1, Fidelity.Exact), navigation[0]);
        Assert.Equal(new MappedPosition(20, Fidelity.Atom), navigation[1]);

        MappedSpan[] spans = m.OriginalToVirtualSpans(R(10, 13), Feature.Definition);
        Assert.Equal(2, spans.Length);
        Assert.Equal(R(0, 3), spans[0].Span);
        Assert.Equal(R(20, 25), spans[1].Span);
    }

    [Fact]
    public void TestOriginalToVirtualOverlappingSpans()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 6, 0, 6, Kind.Verbatim, Feature.Hover),
            S(10, 12, 2, 4, Kind.Verbatim, Feature.Hover),
            S(20, 24, 3, 7, Kind.Verbatim, Feature.Hover),
        ]);
        Assert.Equal(
            [new MappedPosition(3, Fidelity.Exact), new MappedPosition(11, Fidelity.Exact), new MappedPosition(20, Fidelity.Exact)],
            m.OriginalToVirtualPositions(3, Feature.Hover));
        Assert.Equal(
            [new MappedSpan(R(3, 4), Fidelity.Exact), new MappedSpan(R(11, 12), Fidelity.Exact), new MappedSpan(R(20, 21), Fidelity.Exact)],
            m.OriginalToVirtualSpans(R(3, 4), Feature.Hover));
    }

    [Fact]
    public void TestOriginalToVirtualPositionFindsEarlyCoveringSegment()
    {
        // Binary search lands near [90,95), which does not contain 97. The interval index must still find the earlier
        // [0,100) segment without scanning every segment whose start precedes the query.
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 100, 0, 100, Kind.Verbatim, Feature.Hover),
            S(100, 105, 80, 85, Kind.Verbatim, Feature.Hover),
            S(105, 110, 90, 95, Kind.Verbatim, Feature.Hover),
            S(110, 113, 100, 103, Kind.Verbatim, Feature.Hover),
        ]);
        Assert.Equal([new MappedPosition(97, Fidelity.Exact)], m.OriginalToVirtualPositions(97, Feature.Hover));
        Assert.Equal([new MappedSpan(R(97, 98), Fidelity.Exact)], m.OriginalToVirtualSpans(R(97, 98), Feature.Hover));

        // Point lookup includes both sides of a shared endpoint, including an early interval found through the max-end
        // tree. Nonempty span lookup treats segment ends as exclusive and uses only the right segment.
        Assert.Equal([new MappedPosition(100, Fidelity.Exact), new MappedPosition(110, Fidelity.Exact)], m.OriginalToVirtualPositions(100, Feature.Hover));
        Assert.Equal([new MappedSpan(R(110, 111), Fidelity.Exact)], m.OriginalToVirtualSpans(R(100, 101), Feature.Hover));
    }

    [Fact]
    public void TestOriginalToVirtualOverlapFallsBackFromDisabledContainer()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 6, 0, 6, Kind.Verbatim, Feature.Definition),
            S(10, 13, 0, 3, Kind.Verbatim, Feature.Hover),
            S(13, 16, 3, 6, Kind.Verbatim, Feature.Hover),
        ]);
        Assert.Equal([new MappedSpan(R(11, 15), Fidelity.Approximate)], m.OriginalToVirtualSpans(R(1, 5), Feature.Hover));
    }

    [Fact]
    public void TestOriginalToVirtualCrossGroupProjections()
    {
        SpanMap m = SpanMapUtil.New(
        [
            S(0, 2, 0, 2, Kind.Verbatim, Feature.Hover),
            S(2, 4, 2, 4, Kind.Verbatim, Feature.Hover),
            S(10, 12, 0, 2, Kind.Verbatim, Feature.Hover),
            S(12, 14, 2, 4, Kind.Verbatim, Feature.Hover),
        ]);
        MappedSpan[] spans = m.OriginalToVirtualSpans(R(1, 3), Feature.Hover);
        Assert.Equal(2, spans.Length);
        Assert.Equal(R(1, 3), spans[0].Span);
        Assert.Equal(R(11, 13), spans[1].Span);
        foreach (MappedSpan mapped in spans)
        {
            Assert.Equal(Fidelity.Approximate, mapped.Fidelity);
        }
    }

    [Fact]
    public void TestOriginalToVirtualExplicitZeroFeatures()
    {
        SpanMap m = SpanMapUtil.New([S(0, 3, 10, 13, Kind.Verbatim, Feature.None)]);
        Assert.Equal(0, m.OriginalToVirtualPositions(11, Feature.Hover)?.Length ?? 0);
        Assert.Equal(0, m.OriginalToVirtualPositions(11, Feature.Definition)?.Length ?? 0);
        Assert.Equal(0, m.OriginalToVirtualSpans(R(10, 13), Feature.Hover)?.Length ?? 0);

        var (data, err) = m.Marshal();
        Assert.Null(err);
        Assert.Equal("[[0,3,10,3,0,0]]", data);
        var (decoded, decodeErr) = SpanMapUtil.Unmarshal(data);
        Assert.Null(decodeErr);
        Assert.Equal(Feature.None, decoded.Segments()[0].Features);

        var (legacy, legacyErr) = SpanMapUtil.Unmarshal("[[0,3,10,3,0]]");
        Assert.Null(legacyErr);
        Assert.Equal(Feature.All, legacy.Segments()[0].Features);
        Assert.Single(legacy.OriginalToVirtualPositions(11, Feature.Hover));
    }

    [Fact]
    public void TestFeatureParticipationOriginalAndVirtual()
    {
        SpanMap m = SpanMapUtil.New([S(0, 3, 10, 13, Kind.Verbatim, Feature.Hover), S(3, 6, 20, 23, Kind.Verbatim, Feature.Completion)]);

        Assert.Single(m.OriginalToVirtualPositions(11, Feature.Hover));
        Assert.Equal(0, m.OriginalToVirtualPositions(11, Feature.Completion)?.Length ?? 0);

        var (mapped, fidelity) = m.VirtualToOriginalSpanForFeature(R(0, 3), Feature.Hover);
        Assert.Equal(R(10, 13), mapped);
        Assert.Equal(Fidelity.Exact, fidelity);
        (_, fidelity) = m.VirtualToOriginalSpanForFeature(R(0, 3), Feature.Completion);
        Assert.Equal(Fidelity.None, fidelity);

        // Diagnostics and edit safety use unfiltered geometry and cannot be disabled by feature flags.
        (mapped, fidelity) = m.VirtualToOriginalSpan(R(0, 3));
        Assert.Equal(R(10, 13), mapped);
        Assert.Equal(Fidelity.Exact, fidelity);
    }

    [Fact]
    public void TestOriginalToVirtualSpanRoundTrip()
    {
        // Original spans are out of order relative to virtual spans, exercising the reverse index.
        SpanMap m = SpanMapUtil.New([S(0, 10, 200, 210, Kind.Verbatim, Feature.All), S(10, 20, 100, 110, Kind.Verbatim, Feature.All)]);
        foreach (TextRange r in new[] { R(2, 8), R(12, 18) })
        {
            var (orig, fidelity) = m.VirtualToOriginalSpan(r);
            Assert.Equal(Fidelity.Exact, fidelity);
            MappedSpan[] back = m.OriginalToVirtualSpans(orig, Feature.All);
            Assert.Single(back);
            Assert.Equal(Fidelity.Exact, back[0].Fidelity);
            Assert.Equal(r.Pos, back[0].Span.Pos);
            Assert.Equal(r.End, back[0].Span.End);
        }
    }

    [Fact]
    public void TestMarshalRoundTrip()
    {
        SpanMap original = SpanMapUtil.New([S(3, 14, 60, 71, Kind.Atom), S(14, 24, 71, 81, Kind.Verbatim)]);
        var (data, err) = original.Marshal();
        Assert.Null(err);
        var (decoded, decodeErr) = SpanMapUtil.Unmarshal(data);
        Assert.Null(decodeErr);
        foreach (TextRange r in new[] { R(1, 2), R(4, 10), R(16, 20) })
        {
            Assert.Equal(original.VirtualToOriginalSpan(r), decoded.VirtualToOriginalSpan(r));
        }
    }

    [Fact]
    public void TestSegmentTuples()
    {
        int[][] tuples =
        [
            [0, 3, 10, 3, (int)Kind.Verbatim],
            [3, 2, 20, 4, (int)Kind.Alias, (int)Feature.None],
            [5, 2, 30, 2, (int)Kind.Atom, (int)(Feature.Hover | Feature.Rename)],
        ];
        var (m, err) = SpanMapUtil.FromTuples(tuples);
        Assert.Null(err);
        Assert.Equal(Feature.All, m.Segments()[0].Features);
        Assert.Equal(Feature.None, m.Segments()[1].Features);
        Assert.Equal(5, m.Segments()[1].VirtualEnd);
        Assert.Equal(24, m.Segments()[1].OriginalEnd);
        Assert.Equal(tuples, m.Tuples());
        var (encoded, marshalErr) = m.Marshal();
        Assert.Null(marshalErr);
        var (decoded, decodeErr) = SpanMapUtil.Unmarshal(encoded);
        Assert.Null(decodeErr);
        Assert.Equal(tuples, decoded.Tuples());
    }

    [Fact]
    public void TestInvalidSegmentTupleLengths()
    {
        foreach (int[] tuple in new int[][] { null, [], [0, 1, 0, 1], [0, 1, 0, 1, 0, 0, 0] })
        {
            var (m, err) = SpanMapUtil.FromTuples([[0, 1, 0, 1, 0], tuple]);
            Assert.Null(m);
            Assert.Contains("span map segment 1: expected 5 or 6 values", err.Message, System.StringComparison.Ordinal);
        }
        foreach (int[][] tuples in new int[][][] { null, [] })
        {
            var (m, err) = SpanMapUtil.FromTuples(tuples);
            Assert.Null(err);
            Assert.Empty(m.Segments());
            var (encoded, marshalErr) = m.Marshal();
            Assert.Null(marshalErr);
            Assert.Equal("[]", encoded);
        }
    }

    public static TheoryData<string, Segment[], MappingErrorKind, bool> ValidateCases()
    {
        const string transformed = "const greeting = 1;\n";
        const string original = "<x>const greeting = 1;\n</x>";
        const int scriptStart = 3; // index of "const" in original
        return new()
        {
            { "valid verbatim", [S(0, transformed.Length, scriptStart, scriptStart + transformed.Length, Kind.Verbatim)], default, true },
            { "empty is valid", null, default, true },
            { "gap is allowed", [S(3, transformed.Length, 0, 0, Kind.Atom)], default, true },
            { "overlap", [S(0, 10, 0, 0, Kind.Atom), S(5, transformed.Length, 0, 0, Kind.Atom)], MappingErrorKind.Overlap, false },
            { "original out of bounds", [S(0, transformed.Length, 0, original.Length + 10, Kind.Atom)], MappingErrorKind.OutOfBounds, false },
            { "verbatim text mismatch", [S(0, transformed.Length, 0, transformed.Length, Kind.Verbatim)], MappingErrorKind.VerbatimMismatch, false },
            { "unknown kind", [S(0, 1, 0, 1, (Kind)3)], MappingErrorKind.Kind, false },
        };
    }

    [Theory]
    [MemberData(nameof(ValidateCases))]
    public void TestValidate(string name, Segment[] segs, MappingErrorKind wantKind, bool wantOK)
    {
        _ = name;
        MappingError problem = SpanMapUtil.New(segs).Validate("const greeting = 1;\n", "<x>const greeting = 1;\n</x>");
        if (wantOK)
        {
            Assert.True(problem == null, "expected valid, got " + problem?.Message);
            return;
        }
        Assert.NotNull(problem);
        Assert.Equal(wantKind, problem.Kind);
    }

    public static TheoryData<string, Segment[], MappingErrorKind, bool> ValidateOverlapCases() => new()
    {
        { "identical duplicate group", [S(0, 3, 0, 3, Kind.Verbatim, Feature.Definition), S(3, 6, 0, 3, Kind.Verbatim, Feature.Hover)], default, true },
        { "partial original overlap is valid", [S(0, 3, 0, 3, Kind.Atom), S(3, 6, 2, 5, Kind.Atom)], default, true },
        { "nested original overlap is valid", [S(0, 5, 0, 5, Kind.Atom), S(5, 6, 1, 4, Kind.Atom)], default, true },
        { "duplicate without explicit features is tolerant", [S(0, 3, 0, 3, Kind.Atom), S(3, 6, 0, 3, Kind.Atom, Feature.Definition)], default, true },
        { "duplicate with shared feature members is tolerant", [S(0, 3, 0, 3, Kind.Atom, Feature.Hover), S(3, 6, 0, 3, Kind.Atom, Feature.Hover | Feature.Definition)], default, true },
        { "features on sole cover are valid", [S(0, 3, 0, 3, Kind.Atom, Feature.Definition)], default, true },
        { "unknown feature flag", [S(0, 3, 0, 3, Kind.Atom, (Feature)(1 << 22))], MappingErrorKind.Feature, false },
    };

    [Theory]
    [MemberData(nameof(ValidateOverlapCases))]
    public void TestValidateOriginalOverlapAndFeatures(string name, Segment[] segments, MappingErrorKind wantKind, bool valid)
    {
        _ = name;
        MappingError problem = SpanMapUtil.New(segments).Validate("abcabc", "abcdef");
        if (valid)
        {
            Assert.True(problem == null, "expected valid, got " + problem?.Message);
            return;
        }
        Assert.NotNull(problem);
        Assert.Equal(wantKind, problem.Kind);
    }

    [Fact]
    public void TestValidateNilIsValid()
    {
        SpanMap m = null;
        Assert.Null(m.Validate("abc", "abc"));
    }
}
