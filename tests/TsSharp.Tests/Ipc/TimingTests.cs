// Ported from TypeScript v7.1.2: tsc/internal/ipc/timing_test.go (durations are Go time.Duration nanoseconds)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Ipc;
using Xunit;

namespace TsSharp.Tests.Ipc;

public sealed class TimingTests
{
    private const long Nanosecond = 1;
    private const long Microsecond = 1000 * Nanosecond;
    private const long Millisecond = 1000 * Microsecond;
    private const long Second = 1000 * Millisecond;

    [Fact]
    public void TestTimingCollector_AccumulatesTotalsAndRecordsRecentRequests()
    {
        var c = IpcUtil.newTimingCollector();
        c.record("getSourceFile", 2 * Millisecond);
        c.record("getSymbolAtPosition", 500 * Microsecond);

        var snap = c.snapshot();
        Assert.True(snap.Enabled);
        Assert.Equal(2UL, snap.Totals.RequestCount);
        Assert.Equal(2.5, snap.Totals.TotalProcessingTimeMs);
        Assert.Equal(2, snap.RecentRequests!.Length);
        Assert.Equal("getSourceFile", snap.RecentRequests[0].Method);
        Assert.Equal(2.0, snap.RecentRequests[0].ProcessingTimeMs);
        Assert.Equal("getSymbolAtPosition", snap.RecentRequests[1].Method);
        Assert.Equal(0.5, snap.RecentRequests[1].ProcessingTimeMs);
    }

    [Fact]
    public void TestTimingCollector_RingBufferRetainsOnlyTheMostRecentRequestsOldestToNewest()
    {
        var c = IpcUtil.newTimingCollector();
        string[] methods = ["a", "b", "c", "d", "e", "f", "g"];
        foreach (string m in methods)
        {
            c.record(m, Millisecond);
        }

        var snap = c.snapshot();
        Assert.Equal(7UL, snap.Totals.RequestCount);
        Assert.Equal(IpcUtil.serverRecentRequestCapacity, snap.RecentRequests!.Length);

        // Expect the last 5 methods, oldest to newest.
        string[] want = methods[(methods.Length - IpcUtil.serverRecentRequestCapacity)..];
        for (int i = 0; i < want.Length; i++)
        {
            Assert.Equal(want[i], snap.RecentRequests[i].Method);
        }
    }

    [Fact]
    public void TestTimingCollector_NegativeDurationsClampToZero()
    {
        var c = IpcUtil.newTimingCollector();
        c.record("x", -5 * Second);
        var snap = c.snapshot();
        Assert.Equal(0.0, snap.Totals.TotalProcessingTimeMs);
        Assert.Equal(0.0, snap.RecentRequests![0].ProcessingTimeMs);
    }

    [Fact]
    public void TestServerTimingSnapshotDisabled()
    {
        var snap = IpcUtil.serverTimingSnapshot(null);
        Assert.False(snap.Enabled);
        Assert.Equal(0UL, snap.Totals.RequestCount);
        Assert.Empty(snap.RecentRequests!);
    }

    [Fact]
    public void TestTimingCollectorReset()
    {
        var c = IpcUtil.newTimingCollector();
        c.record("a", Millisecond);
        c.record("b", Millisecond);
        c.reset();

        var snap = c.snapshot();
        Assert.True(snap.Enabled);
        Assert.Equal(0UL, snap.Totals.RequestCount);
        Assert.Equal(0.0, snap.Totals.TotalProcessingTimeMs);
        Assert.Empty(snap.RecentRequests!);

        // The collector remains usable after a reset.
        c.record("c", 2 * Millisecond);
        snap = c.snapshot();
        Assert.Equal(1UL, snap.Totals.RequestCount);
        Assert.Equal("c", snap.RecentRequests![0].Method);
    }

    [Fact]
    public void TestDurationToMillis()
    {
        Assert.Equal(1.5, IpcUtil.durationToMillis(1500 * Microsecond));
        Assert.Equal(0.0, IpcUtil.durationToMillis(0));
        Assert.Equal(0.0, IpcUtil.durationToMillis(-5 * Second));
        // Sub-microsecond durations retain precision rather than truncating to 0.
        Assert.Equal(0.0005, IpcUtil.durationToMillis(500 * Nanosecond));
        Assert.Equal(0.001234, IpcUtil.durationToMillis(1234 * Nanosecond));
    }
}
