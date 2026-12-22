// Ported from TypeScript v7.1.2: tsc/internal/fswatch/debounce.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>
/// Go: <c>debounce</c>. debounce batches filesystem events for one backend. Each watcher owns one debounce instance,
/// created lazily on first subscribe and living for the process lifetime. The background goroutine costs nothing when
/// idle.
///
/// Per-backend (rather than process-wide) isolation means a slow user callback on one backend cannot starve event
/// delivery on the others.
///
/// Internally uses a resettable latch: the loop blocks until trigger() is called, then coalesces for minWaitTime
/// before firing callbacks.
/// </summary>
internal sealed class debounceState
{
    internal static readonly TimeSpan defaultMinWaitTime = TimeSpan.FromMilliseconds(50);
    internal static readonly TimeSpan defaultMaxWaitTime = TimeSpan.FromMilliseconds(500);

    internal static TimeSpan minWaitTime = defaultMinWaitTime;
    internal static TimeSpan maxWaitTime = defaultMaxWaitTime;

    private readonly Lock mu = new();
    private readonly Dictionary<object, Action> callbacks;
    private DateTime lastTime;

    // Latch state: waitCh is the persistent gate (closed = signalled),
    // triggerCh is replaced on each trigger for timed waits.
    private readonly Lock latchMu = new();
    private GoDoneChan waitCh;
    private GoDoneChan triggerCh;
    private bool notified;

    private debounceState()
    {
        callbacks = new Dictionary<object, Action>(ReferenceEqualityComparer.Instance);
    }

    internal static debounceState newDebounce()
    {
        var d = new debounceState();
        GoRoutine.Go(d.loop);
        return d;
    }

    /// <summary>add registers a callback under key.</summary>
    internal void add(object key, Action cb)
    {
        lock (mu)
        {
            callbacks[key] = cb;
        }
    }

    /// <summary>remove deregisters the callback for key.</summary>
    internal void remove(object key)
    {
        lock (mu)
        {
            callbacks.Remove(key);
        }
    }

    /// <summary>trigger wakes the debounce loop.</summary>
    internal void trigger()
    {
        lock (latchMu)
        {
            if (!notified)
            {
                notified = true;
                waitChLocked().Close();
            }
            triggerChLocked().Close();
            triggerCh = new GoDoneChan();
        }
    }

    private void loop()
    {
        while (true)
        {
            latchWait();
            notifyIfReady();
        }
    }

    private void notifyIfReady()
    {
        bool fire;
        lock (mu)
        {
            var now = DateTime.UtcNow;
            var gap = now - lastTime;
            fire = gap > maxWaitTime;
            if (fire)
            {
                lastTime = now;
            }
        }
        if (fire)
        {
            fireCallbacks();
            return;
        }
        coalesceWait();
    }

    private void coalesceWait()
    {
        GoDoneChan ch;
        lock (latchMu)
        {
            ch = triggerChLocked();
        }
        if (ch.Wait(minWaitTime))
        {
            // Do nothing; new event triggered, fire on the next tick.
            return;
        }
        fireCallbacks();
    }

    /// <summary>fireCallbacks snapshots and invokes all registered callbacks.</summary>
    private void fireCallbacks()
    {
        List<Action> cbs;
        lock (mu)
        {
            lastTime = DateTime.UtcNow;
            cbs = new List<Action>(callbacks.Values);
        }

        latchReset();

        foreach (var cb in cbs)
        {
            cb();
        }
    }

    // ----- latch helpers (replace signal_) ------------------------------------

    private GoDoneChan waitChLocked() => waitCh ??= new GoDoneChan();

    private GoDoneChan triggerChLocked() => triggerCh ??= new GoDoneChan();

    private void latchWait()
    {
        GoDoneChan ch;
        lock (latchMu)
        {
            ch = waitChLocked();
        }
        ch.Wait();
    }

    private void latchReset()
    {
        lock (latchMu)
        {
            if (notified)
            {
                notified = false;
                waitCh = new GoDoneChan();
            }
        }
    }
}
