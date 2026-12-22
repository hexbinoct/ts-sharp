// Ported from TypeScript v7.1.2: tsc/internal/spanmap/spanmap.go (Unmarshal, FromTuples, Marshal, Tuples) and
// types_generated.go (SegmentTuple) — the JSON tuple form content mappers exchange.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Json;

namespace TsSharp.SpanMapping;

public static partial class SpanMapUtil
{
    /// <summary>
    /// Go: <c>spanmap.SegmentTuple</c> (<c>[]int32</c>), encoded as [virtualStart, virtualLength, originalStart,
    /// originalLength, kind, features?]. Unmarshals one tuple (Go: json.Unmarshal into []int32); null yields nil.
    /// </summary>
    public static int[] ReadSegmentTuple(Decoder dec)
    {
        var tuple = new List<int>(6);
        if (!JsonUtil.ReadArray(dec, "spanmap.SegmentTuple", () => tuple.Add(JsonUtil.ReadInt32(dec, 0))))
        {
            return null;
        }
        return tuple.ToArray();
    }

    /// <summary>
    /// Unmarshal decodes a SpanMap from the JSON tuple form produced by an out-of-process content mapper. Five-element
    /// tuples omit features and are normalized to FeatureAll; six-element tuples preserve the explicit feature mask,
    /// including FeatureNone.
    /// </summary>
    public static (SpanMap map, Exception err) Unmarshal(string data)
    {
        var tuples = new tupleList();
        Exception err = JsonUtil.Unmarshal(data, tuples);
        if (err != null)
        {
            return (null, err);
        }
        return FromTuples(tuples.Tuples?.ToArray());
    }

    /// <summary>Go: <c>[]SegmentTuple</c> as an unmarshal target.</summary>
    private sealed class tupleList : UnmarshalerFrom
    {
        public List<int[]> Tuples;

        public void UnmarshalJSONFrom(Decoder dec)
        {
            var list = new List<int[]>();
            if (JsonUtil.ReadArray(dec, "[]spanmap.SegmentTuple", () => list.Add(ReadSegmentTuple(dec))))
            {
                Tuples = list;
            }
        }
    }

    /// <summary>FromTuples decodes span map tuples, defaulting omitted features to FeatureAll.</summary>
    public static (SpanMap map, Exception err) FromTuples(int[][] tuples)
    {
        tuples ??= [];
        var segments = new Segment[tuples.Length];
        for (int i = 0; i < tuples.Length; i++)
        {
            int[] t = tuples[i] ?? [];
            if (t.Length != 5 && t.Length != 6)
            {
                return (null, GoErrors.Errorf("span map segment " + i.ToString(CultureInfo.InvariantCulture) + ": expected 5 or 6 values, got " + t.Length.ToString(CultureInfo.InvariantCulture)));
            }
            segments[i] = new Segment
            {
                VirtualStart = t[0],
                VirtualEnd = unchecked(t[0] + t[1]),
                OriginalStart = t[2],
                OriginalEnd = unchecked(t[2] + t[3]),
                Kind = (Kind)t[4],
                Features = Feature.All,
            };
            if (t.Length == 6)
            {
                segments[i].Features = (Feature)t[5];
            }
        }
        return (New(segments), null);
    }
}

public static partial class SpanMapExtensions
{
    /// <summary>
    /// Marshal encodes a SpanMap into the JSON tuple form. FeatureAll uses the backward-compatible five-element tuple;
    /// every other feature mask is emitted as a sixth element.
    /// </summary>
    public static (string data, Exception err) Marshal(this SpanMap m) => JsonUtil.Marshal(m.Tuples());

    /// <summary>Tuples encodes segments as wire tuples, omitting the feature mask only for FeatureAll.</summary>
    public static int[][] Tuples(this SpanMap m)
    {
        var tuples = new int[m.segments.Length][];
        for (int i = 0; i < m.segments.Length; i++)
        {
            Segment s = m.segments[i];
            tuples[i] = s.Features != Feature.All
                ? [s.VirtualStart, s.VirtualEnd - s.VirtualStart, s.OriginalStart, s.OriginalEnd - s.OriginalStart, (int)s.Kind, (int)s.Features]
                : [s.VirtualStart, s.VirtualEnd - s.VirtualStart, s.OriginalStart, s.OriginalEnd - s.OriginalStart, (int)s.Kind];
        }
        return tuples;
    }
}
