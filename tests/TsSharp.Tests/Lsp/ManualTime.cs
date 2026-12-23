// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TsSharp.Tests.Lsp;

/// <summary>Time that goes on only when a test says so. Timers fire on the thread of the test. Go's tests use <c>testing/synctest</c>.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private TimeSpan _now;

    /// <summary>How much too early timers fire. Those of the system do, by parts of a millisecond.</summary>
    internal TimeSpan Early;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _now.Ticks;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert(period);
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    private static void Assert(TimeSpan period) => Xunit.Assert.Equal(Timeout.InfiniteTimeSpan, period);

    internal void Advance(TimeSpan time)
    {
        TimeSpan end = _now + time;
        while (true)
        {
            ManualTimer? next = null;
            foreach (ManualTimer timer in _timers)
            {
                if (timer.Due <= end && (next is null || timer.Due < next.Due)) next = timer;
            }
            if (next is null) break;
            if (next.Due > _now) _now = next.Due.Value;
            next.Due = null;
            next.Fire();
        }
        _now = end;
    }

    private sealed class ManualTimer(ManualTime time, Action fire) : ITimer
    {
        internal TimeSpan? Due;

        internal Action Fire => fire;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Assert(period);
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + (dueTime > time.Early ? dueTime - time.Early : TimeSpan.Zero);
            return true;
        }

        public void Dispose() => time._timers.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
    }
}
