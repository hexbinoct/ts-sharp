// C#-only scheduling of dependent work (Go: orchestrator.go rangeTasks + buildtask.go waitOnUpstream).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.Execute.Build;

/// <summary>
/// Runs a graph of dependent items on at most N workers, starting an item only when everything it depends on is done.
/// <para>
/// Go hands the projects to N builder goroutines in a fixed order, and a builder blocks until its project's upstreams
/// are done. A blocked goroutine frees its processor; a blocked thread-pool thread does not, so waiting builders took
/// workers away from the parallel checkers of the project everybody was waiting for. Here nothing waits: finishing an
/// item releases its dependents. Among ready items the one with the longest remaining chain of work goes first, since
/// that chain bounds the build's wall time.
/// </para>
/// Only the start order differs from Go. Reports do not depend on it: each project buffers its output, and the
/// orchestrator reports in build order.
/// </summary>
internal sealed class ReadyScheduler
{
    private readonly int[] _missing; // unfinished upstreams per item
    private readonly List<int>?[] _downstream;
    private readonly long[] _chain; // weight of the heaviest path from the item to the end, itself included
    private readonly Action<int> _run;
    private readonly int _maxWorkers;
    private readonly Lock _mu = new();
    private readonly PriorityQueue<int, (long chain, int index)> _ready = new();
    private readonly IWorkGroup _wg = CoreUtil.NewWorkGroup(0);
    private int _workers;
    private ExceptionDispatchInfo? _error;

    private ReadyScheduler(ReadOnlySpan<int[]> upstream, ReadOnlySpan<long> weights, int maxWorkers, Action<int> run)
    {
        int n = upstream.Length;
        _missing = new int[n];
        _downstream = new List<int>?[n];
        _chain = new long[n];
        _run = run;
        _maxWorkers = maxWorkers;
        for (int i = 0; i < n; i++)
        {
            _missing[i] = upstream[i].Length;
            foreach (int u in upstream[i])
            {
                if (u >= i)
                {
                    throw new ArgumentException("items must come after the items they depend on");
                }
                (_downstream[u] ??= []).Add(i);
            }
        }
        for (int i = n - 1; i >= 0; i--)
        {
            long longest = 0;
            foreach (int d in _downstream[i] ?? [])
            {
                longest = Math.Max(longest, _chain[d]);
            }
            _chain[i] = weights[i] + longest;
        }
    }

    /// <summary>Runs every item and returns when all are done. <paramref name="upstream"/>[i] lists the distinct items i
    /// depends on, all of them before i. The first exception thrown by <paramref name="run"/> is rethrown at the end.</summary>
    internal static void Run(ReadOnlySpan<int[]> upstream, ReadOnlySpan<long> weights, int maxWorkers, Action<int> run)
    {
        var s = new ReadyScheduler(upstream, weights, maxWorkers, run);
        lock (s._mu)
        {
            for (int i = 0; i < s._missing.Length; i++)
            {
                if (s._missing[i] == 0)
                {
                    s._ready.Enqueue(i, (-s._chain[i], i));
                }
            }
            s.startWorkers(alreadyTaken: 0);
        }
        s._wg.RunAndWait();
        s._error?.Throw();
    }

    // Called with _mu held: one more worker per ready item in excess of those that running workers are about to take.
    private void startWorkers(int alreadyTaken)
    {
        for (int waiting = _ready.Count - alreadyTaken; waiting > 0 && _workers < _maxWorkers; waiting--)
        {
            _workers++;
            _wg.Queue(work);
        }
    }

    private void work()
    {
        int done = -1;
        while (true)
        {
            int item;
            lock (_mu)
            {
                if (done >= 0)
                {
                    foreach (int d in _downstream[done] ?? [])
                    {
                        if (--_missing[d] == 0)
                        {
                            _ready.Enqueue(d, (-_chain[d], d));
                        }
                    }
                    startWorkers(alreadyTaken: 1); // the best ready item is this worker's
                }
                if (!_ready.TryDequeue(out item, out _))
                {
                    _workers--;
                    return;
                }
            }
            try
            {
                _run(item);
            }
            catch (Exception e)
            {
                // Dependents still run, as in Go's deferred unblockDownstream; they see the upstream's failed status.
                Interlocked.CompareExchange(ref _error, ExceptionDispatchInfo.Capture(e), null);
            }
            done = item;
        }
    }
}
