// Ported from TypeScript v7.1.2: tsc/internal/core/workgroup.go, semaphore.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace TsSharp.Core;

/// <summary>Go: <c>core.Semaphore</c>. <c>Acquire</c> returns the release function.</summary>
public interface ISemaphore
{
    Action Acquire();

    (Action release, bool acquired) TryAcquire(Context ctx);
}

/// <summary>Go: <c>core.UnlimitedSemaphore</c>.</summary>
public sealed class UnlimitedSemaphore : ISemaphore
{
    public static readonly UnlimitedSemaphore Instance = new();

    private static readonly Action s_noop = static () => { };

    public Action Acquire() => s_noop;

    public (Action release, bool acquired) TryAcquire(Context ctx) => (s_noop, true);
}

/// <summary>Go: <c>core.LimitedSemaphore</c> (a buffered channel of size maxConcurrency).</summary>
public sealed class LimitedSemaphore : ISemaphore
{
    private static readonly Action s_noop = static () => { };
    private readonly SemaphoreSlim _ch;
    private readonly Action _release;

    public LimitedSemaphore(int maxConcurrency)
    {
        if (maxConcurrency <= 0)
        {
            throw new InvalidOperationException("maxConcurrency must be positive");
        }
        _ch = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        _release = () => _ch.Release();
    }

    public Action Acquire()
    {
        _ch.Wait();
        return _release;
    }

    public (Action release, bool acquired) TryAcquire(Context ctx)
    {
        try
        {
            _ch.Wait(ctx.CancellationToken);
            return (_release, true);
        }
        catch (OperationCanceledException)
        {
            return (s_noop, false);
        }
    }
}

/// <summary>Go: <c>core.WorkGroup</c>.</summary>
public interface IWorkGroup
{
    /// <summary>Queues a function to run. It may be invoked immediately, or deferred until <see cref="RunAndWait"/>.
    /// It is not safe to call Queue after RunAndWait has returned.</summary>
    void Queue(Action fn);

    /// <summary>Runs all queued functions, blocking until they have all completed.</summary>
    void RunAndWait();
}

public static partial class CoreUtil
{
    /// <summary>A concurrency of 1 runs the functions on the thread that calls RunAndWait; 0 means no limit.</summary>
    public static IWorkGroup NewWorkGroup(int concurrency)
    {
        switch (concurrency)
        {
            case 0:
                return new ParallelWorkGroup(0);
            case 1:
                return new SingleThreadedWorkGroup();
        }
        return new ParallelWorkGroup(concurrency);
    }

    public static int WorkGroupConcurrency(bool singleThreaded) => singleThreaded ? 1 : 0;

    /// <summary>Go: <c>core.NewLimitedSemaphore</c>.</summary>
    public static LimitedSemaphore NewLimitedSemaphore(int maxConcurrency) => new(maxConcurrency);
}

/// <summary>
/// Go: <c>parallelWorkGroup</c>. Go starts one goroutine per function and limits how many run at once with a
/// semaphore. PERF: instead of parking thread-pool threads on a semaphore, at most <c>limit</c> drain loops run on the
/// thread pool and pull queued functions (same observable semantics: functions may Queue more work, RunAndWait waits
/// for all of them). The first exception thrown by a function is rethrown from <see cref="RunAndWait"/> (Go would crash).
/// Goroutines that block cost nothing in Go, but blocked thread-pool threads starve the pool (it injects threads about
/// twice a second): a function that waits for a lock whose holder is itself in a nested RunAndWait could stall for
/// seconds. So RunAndWait first runs the group's still-queued functions on the waiting thread (as one more drainer,
/// within the limit), and unlimited groups queue their functions too, so the waiter can take them.
/// </summary>
internal sealed class ParallelWorkGroup : IWorkGroup
{
    private readonly int _limit; // 0 = unlimited
    private readonly ConcurrentQueue<Action> _queue = new();
    private TaskCompletionSource? _waiter; // set by RunAndWait when it has to block
    private int _pending; // queued + running
    private int _activeDrainers;
    private int _done;
    private ExceptionDispatchInfo? _error;

    public ParallelWorkGroup(int limit)
    {
        _limit = limit;
    }

    public void Queue(Action fn)
    {
        if (Volatile.Read(ref _done) != 0)
        {
            throw new InvalidOperationException("Queue called after RunAndWait returned");
        }
        Interlocked.Increment(ref _pending);
        _queue.Enqueue(fn);
        if (_limit == 0)
        {
            // One pool item per function; it runs whichever function is still queued (RunAndWait may have taken it).
            ThreadPool.UnsafeQueueUserWorkItem(static wg =>
            {
                if (wg._queue.TryDequeue(out Action? queued))
                {
                    wg.Run(queued);
                }
            }, this, preferLocal: false);
            return;
        }
        TryStartDrainer();
    }

    private void TryStartDrainer()
    {
        while (true)
        {
            int active = Volatile.Read(ref _activeDrainers);
            if (active >= _limit || _queue.IsEmpty)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _activeDrainers, active + 1, active) == active)
            {
                ThreadPool.UnsafeQueueUserWorkItem(static wg => wg.Drain(), this, preferLocal: false);
                return;
            }
        }
    }

    private void Drain()
    {
        while (true)
        {
            while (_queue.TryDequeue(out Action? fn))
            {
                Run(fn);
            }
            Interlocked.Decrement(ref _activeDrainers);
            // Re-check: an item may have been enqueued after our last TryDequeue but before the decrement.
            if (_queue.IsEmpty)
            {
                return;
            }
            int active = Volatile.Read(ref _activeDrainers);
            if (active >= _limit || Interlocked.CompareExchange(ref _activeDrainers, active + 1, active) != active)
            {
                return;
            }
        }
    }

    /// <summary>Runs queued functions on the RunAndWait thread, taking a drainer slot when the group is limited.</summary>
    private void help()
    {
        if (_limit == 0)
        {
            while (_queue.TryDequeue(out Action? fn))
            {
                Run(fn);
            }
            return;
        }
        while (!_queue.IsEmpty)
        {
            int active = Volatile.Read(ref _activeDrainers);
            if (active >= _limit)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _activeDrainers, active + 1, active) == active)
            {
                while (_queue.TryDequeue(out Action? fn))
                {
                    Run(fn);
                }
                Interlocked.Decrement(ref _activeDrainers);
                // Items queued after our last TryDequeue are picked up by a pool drainer.
                TryStartDrainer();
                return;
            }
        }
    }

    private void Run(Action fn)
    {
        try
        {
            fn();
        }
        catch (Exception e)
        {
            Interlocked.CompareExchange(ref _error, ExceptionDispatchInfo.Capture(e), null);
        }
        finally
        {
            if (Interlocked.Decrement(ref _pending) == 0)
            {
                Volatile.Read(ref _waiter)?.TrySetResult();
            }
        }
    }

    /// <summary>
    /// Waits for functions other threads are running. The wait is on a Task because that is the one kind of blocking the
    /// thread pool compensates for: when a pool thread blocks here, the pool starts another worker at once (up to one per
    /// core), so nested groups keep all cores busy, as with Go's blocked goroutines. A plain event would hide it.
    /// </summary>
    private void waitForRunning()
    {
        if (Volatile.Read(ref _pending) == 0)
        {
            return;
        }
        var waiter = new TaskCompletionSource();
        Interlocked.Exchange(ref _waiter, waiter); // full fence: Run decrements _pending, then reads _waiter
        if (Volatile.Read(ref _pending) != 0)
        {
            waiter.Task.Wait();
        }
    }

    public void RunAndWait()
    {
        try
        {
            help();
            waitForRunning();
            _error?.Throw();
        }
        finally
        {
            Volatile.Write(ref _done, 1);
        }
    }
}

/// <summary>Go: <c>singleThreadedWorkGroup</c> — runs queued functions on the RunAndWait thread in LIFO order.</summary>
internal sealed class SingleThreadedWorkGroup : IWorkGroup
{
    private readonly Lock _fnsMu = new();
    private readonly List<Action> _fns = [];
    private int _done;

    public void Queue(Action fn)
    {
        if (Volatile.Read(ref _done) != 0)
        {
            throw new InvalidOperationException("Queue called after RunAndWait returned");
        }
        lock (_fnsMu)
        {
            _fns.Add(fn);
        }
    }

    public void RunAndWait()
    {
        try
        {
            while (true)
            {
                Action? fn = Pop();
                if (fn is null)
                {
                    return;
                }
                fn();
            }
        }
        finally
        {
            Volatile.Write(ref _done, 1);
        }
    }

    private Action? Pop()
    {
        lock (_fnsMu)
        {
            if (_fns.Count == 0)
            {
                return null;
            }
            int end = _fns.Count - 1;
            Action fn = _fns[end];
            _fns.RemoveAt(end);
            return fn;
        }
    }
}

/// <summary>
/// Go: <c>core.ThrottleGroup</c> — like errgroup.Group but with global concurrency limiting via a shared semaphore.
/// Go functions return <c>error</c>; here they return an <see cref="Exception"/> or null.
/// </summary>
public sealed class ThrottleGroup
{
    private readonly SemaphoreSlim _semaphore;
    private readonly List<Task> _tasks = [];
    private readonly Lock _lock = new();
    private Exception? _err;

    /// <summary>Go: <c>NewThrottleGroup(ctx, semaphore)</c>; the errgroup's derived context is unused in Go too.</summary>
    public ThrottleGroup(Context ctx, SemaphoreSlim semaphore)
    {
        _ = ctx;
        _semaphore = semaphore;
    }

    /// <summary>Runs <paramref name="fn"/> on the thread pool after acquiring a semaphore slot.</summary>
    public void Go(Func<Exception?> fn)
    {
        Task t = Task.Run(() =>
        {
            // Acquire semaphore slot - this will block until a slot is available
            _semaphore.Wait();
            try
            {
                Exception? err;
                try
                {
                    err = fn();
                }
                catch (Exception e)
                {
                    err = e;
                }
                if (err is not null)
                {
                    Interlocked.CompareExchange(ref _err, err, null);
                }
            }
            finally
            {
                _semaphore.Release();
            }
        });
        lock (_lock)
        {
            _tasks.Add(t);
        }
    }

    /// <summary>Waits for all functions to complete and returns the first error encountered, if any.</summary>
    public Exception? Wait()
    {
        while (true)
        {
            Task[] tasks;
            lock (_lock)
            {
                tasks = _tasks.ToArray();
                _tasks.Clear();
            }
            if (tasks.Length == 0)
            {
                return Volatile.Read(ref _err);
            }
            Task.WaitAll(tasks);
        }
    }
}
