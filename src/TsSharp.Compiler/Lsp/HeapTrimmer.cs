// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime;
using System.Threading;

namespace TsSharp.Lsp;

/// <summary>
/// Gives memory back to the operating system while the user does not need the server. The garbage collector is set up for
/// speed, and lets the heap grow to several times of what is in use. Go calls <c>runtime.GC()</c> after 30 idle seconds.
/// </summary>
internal sealed class HeapTrimmer : IDisposable
{
    /// <summary>With much to give back, a short pause is enough.</summary>
    private static readonly TimeSpan s_shortIdle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_longIdle = TimeSpan.FromSeconds(30);
    private const long MuchMemory = 300L << 20;

    private readonly TimeProvider _time;
    private readonly Func<long> _measure;
    private readonly Action _trim;
    private readonly ITimer _timer;
    private readonly Lock _lock = new();
    private int _running;
    private long _idleSince;

    /// <summary>What the process used after the last trim.</summary>
    private long _baseline;

    /// <param name="measure">The memory of the process, in bytes. Tests replace it, and <paramref name="trim"/>.</param>
    public HeapTrimmer(TimeProvider time, Func<long>? measure = null, Action? trim = null)
    {
        _time = time;
        _measure = measure ?? (static () => Environment.WorkingSet);
        _trim = trim ?? Collect;
        _timer = time.CreateTimer(static trimmer => ((HeapTrimmer)trimmer!).IdleTimeIsOver(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal static void Collect()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>A message of the client is being handled. Several can be, at the same time.</summary>
    public void Begin()
    {
        lock (_lock) _running++;
    }

    public void End()
    {
        lock (_lock)
        {
            if (--_running > 0) return;
            _idleSince = _time.GetTimestamp();
            _timer.Change(s_shortIdle, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>There may be more to give back than when the client was last served.</summary>
    public void StartIdleTime()
    {
        Begin();
        End();
    }

    private void IdleTimeIsOver()
    {
        lock (_lock)
        {
            if (_running > 0) return;
            TimeSpan idle = _time.GetElapsedTime(_idleSince);
            // There was work since the timer fired, or it fired too early: its clock is not as exact as this one.
            if (idle < s_shortIdle)
            {
                WaitFor(s_shortIdle - idle);
                return;
            }
            if (idle < s_longIdle && _measure() - _baseline < MuchMemory)
            {
                WaitFor(s_longIdle - idle);
                return;
            }
        }
        // Not under the lock: a request may begin now. It has to wait for the collection, but not to be read.
        _trim();
        long used = _measure();
        lock (_lock) _baseline = used;
    }

    /// <summary>Timers cut off parts of a millisecond.</summary>
    private void WaitFor(TimeSpan time) => _timer.Change(time + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);

    public void Dispose() => _timer.Dispose();
}
