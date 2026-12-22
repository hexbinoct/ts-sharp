// Ported from TypeScript v7.1.2: tsc/internal/ipc/timing.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go's time.Duration (int64 nanoseconds) is kept as long nanoseconds: TimeSpan's 100ns ticks would lose the
// sub-microsecond precision durationToMillis preserves.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Json;

namespace TsSharp.Ipc;

public static partial class IpcUtil
{
    // Method names for the generic connection-level timing feature, handled by the connection itself rather
    // than the handler when timing collection is enabled.
    public const string MethodGetServerTiming = "getServerTiming";
    public const string MethodResetServerTiming = "resetServerTiming";

    /// <summary>serverRecentRequestCapacity is the number of most-recent requests retained in the server-side timing ring buffer.</summary>
    internal const int serverRecentRequestCapacity = 5;

    internal static timingCollector newTimingCollector() => new();

    /// <summary>serverTimingSnapshot returns the collector's snapshot, or a disabled snapshot when timing collection is not enabled.</summary>
    internal static serverTimingInfo serverTimingSnapshot(timingCollector? c)
    {
        if (c is null)
        {
            return disabledServerTimingInfo();
        }
        return c.snapshot();
    }

    /// <summary>disabledServerTimingInfo is the snapshot returned when timing collection is not enabled.</summary>
    internal static serverTimingInfo disabledServerTimingInfo() => new()
    {
        Enabled = false,
        RecentRequests = [],
    };

    /// <summary>
    /// durationToMillis converts a duration (nanoseconds) to fractional milliseconds, clamped to be non-negative. It
    /// preserves sub-microsecond precision by converting from the full nanosecond duration.
    /// </summary>
    internal static double durationToMillis(long d)
    {
        if (d < 0)
        {
            return 0;
        }
        return (double)d / 1_000_000.0;
    }

    /// <summary>Go: <c>time.Since(start)</c> in nanoseconds, for a start taken with <see cref="Now"/>.</summary>
    internal static long Since(long start) =>
        (long)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency));

    /// <summary>Go: <c>time.Now()</c> as a monotonic timestamp.</summary>
    internal static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
}

/// <summary>serverRequestTiming is a single server-side request's processing-time sample.</summary>
internal struct serverRequestTiming : MarshalerTo
{
    /// <summary>Method is the API method that was handled.</summary>
    public string Method; // json:"method"
    /// <summary>ProcessingTimeMs is the wall-clock time the server spent handling the request, in milliseconds.</summary>
    public double ProcessingTimeMs; // json:"processingTimeMs"
    /// <summary>Timestamp is the Unix time in milliseconds when the request completed.</summary>
    public long Timestamp; // json:"timestamp"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("method"));
        enc.WriteToken(Token.String(Method ?? ""));
        enc.WriteToken(Token.String("processingTimeMs"));
        enc.WriteToken(Token.Float(ProcessingTimeMs));
        enc.WriteToken(Token.String("timestamp"));
        enc.WriteToken(Token.Int(Timestamp));
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>serverTimingTotals holds running totals accumulated across every handled request.</summary>
internal struct serverTimingTotals : MarshalerTo
{
    /// <summary>RequestCount is the total number of requests measured.</summary>
    public ulong RequestCount; // json:"requestCount"
    /// <summary>TotalProcessingTimeMs is the sum of server processing time, in milliseconds.</summary>
    public double TotalProcessingTimeMs; // json:"totalProcessingTimeMs"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("requestCount"));
        enc.WriteToken(Token.Uint(RequestCount));
        enc.WriteToken(Token.String("totalProcessingTimeMs"));
        enc.WriteToken(Token.Float(TotalProcessingTimeMs));
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>
/// serverTimingInfo is a point-in-time snapshot of collected server timing, returned to clients in response to a
/// getServerTiming request.
/// </summary>
internal struct serverTimingInfo : MarshalerTo
{
    /// <summary>Enabled reports whether server-side timing collection is active.</summary>
    public bool Enabled; // json:"enabled"
    /// <summary>Totals are the running totals across every handled request.</summary>
    public serverTimingTotals Totals; // json:"totals"
    /// <summary>RecentRequests are the most recent requests, oldest to newest, up to serverRecentRequestCapacity.</summary>
    public serverRequestTiming[]? RecentRequests; // json:"recentRequests"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("enabled"));
        enc.WriteToken(Token.Bool(Enabled));
        enc.WriteToken(Token.String("totals"));
        Totals.MarshalJSONTo(enc);
        enc.WriteToken(Token.String("recentRequests"));
        // Go v2 encodes a nil slice as [].
        enc.WriteToken(Token.BeginArray);
        foreach (serverRequestTiming request in RecentRequests ?? [])
        {
            request.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndArray);
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>
/// timingCollector accumulates per-request server processing times into running totals and a fixed-size ring buffer of
/// the most recent requests. It is safe for concurrent use so the async connection can record from multiple request
/// goroutines.
/// </summary>
internal sealed class timingCollector
{
    private readonly Lock mu = new();
    private serverTimingTotals totals;
    // ring holds up to serverRecentRequestCapacity entries; once full, head marks the oldest entry.
    private List<serverRequestTiming>? ring;
    private int head;

    /// <summary>record adds a single request's processing time (nanoseconds) to the totals and ring buffer.</summary>
    internal void record(string method, long d)
    {
        double processingMs = IpcUtil.durationToMillis(d);

        lock (mu)
        {
            totals.RequestCount++;
            totals.TotalProcessingTimeMs += processingMs;

            var entry = new serverRequestTiming
            {
                Method = method,
                ProcessingTimeMs = processingMs,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            ring ??= [];
            if (ring.Count < IpcUtil.serverRecentRequestCapacity)
            {
                ring.Add(entry);
            }
            else
            {
                ring[head] = entry;
                head = (head + 1) % IpcUtil.serverRecentRequestCapacity;
            }
        }
    }

    /// <summary>snapshot returns a copy of the currently collected timing information, with recent requests ordered from oldest to newest.</summary>
    internal serverTimingInfo snapshot()
    {
        lock (mu)
        {
            int n = ring?.Count ?? 0;
            var recent = new serverRequestTiming[n];
            for (int i = 0; i < n; i++)
            {
                recent[i] = ring![(head + i) % n];
            }
            return new serverTimingInfo
            {
                Enabled = true,
                Totals = totals,
                RecentRequests = recent,
            };
        }
    }

    /// <summary>reset clears all accumulated totals and recent-request history.</summary>
    internal void reset()
    {
        lock (mu)
        {
            totals = default;
            ring = null;
            head = 0;
        }
    }
}
