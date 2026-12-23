// Ported from TypeScript v7.1.2: tsc/internal/project/background/queue.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.Lsp;

namespace TsSharp.Projects;

/// <summary>
/// The work of a session that no request waits for. Go starts a goroutine for each task; here each has a thread with a large
/// stack of its own (<see cref="RequestThreads"/>) and may block, except that <see cref="EnqueueAsync"/> takes no thread while
/// it waits for a process or a timer. The queue counts tasks from when they are enqueued until they are done.
/// </summary>
/// <param name="onError">Gets what a task throws. (Go would end the process.)</param>
internal sealed class BackgroundQueue(Action<Exception> onError)
{
    private readonly RequestThreads threads = new(TimeSpan.FromSeconds(10));
    private readonly Lock mu = new();
    private readonly ManualResetEventSlim done = new(true);
    private int active;
    private bool closed;

    // For EnqueueInOrder.
    private readonly Queue<Action> ordered = new();
    private bool isOrderedRunning;

    /// <summary>Counts a task that is not running yet. False if the queue is closed.</summary>
    internal bool Hold()
    {
        lock (mu)
        {
            if (closed) return false;
            if (active++ == 0) done.Reset();
            return true;
        }
    }

    internal void Drop()
    {
        lock (mu)
        {
            if (--active == 0) done.Set();
        }
    }

    /// <summary>Does nothing if the queue is closed, or the context is canceled before the task starts.</summary>
    public void Enqueue(Context ctx, Action<Context> fn)
    {
        // Don't start new tasks if context is already cancelled
        if (ctx.Err() is not null || !Hold()) return;
        threads.Run(() => run(ctx, fn));
    }

    /// <summary>
    /// The same, but such tasks run one after another, in the order of these calls.
    /// </summary>
    public void EnqueueInOrder(Context ctx, Action<Context> fn)
    {
        if (ctx.Err() is not null || !Hold()) return;
        lock (mu)
        {
            ordered.Enqueue(() => run(ctx, fn));
            if (isOrderedRunning) return;
            isOrderedRunning = true;
        }
        threads.Run(() =>
        {
            while (true)
            {
                Action? next;
                lock (mu)
                {
                    if (!ordered.TryDequeue(out next))
                    {
                        isOrderedRunning = false;
                        return;
                    }
                }
                next();
            }
        });
    }

    /// <param name="fn">Starts on a thread of the queue. What follows an await must neither block nor recurse deeply.</param>
    public void EnqueueAsync(Context ctx, Func<Context, Task> fn)
    {
        if (ctx.Err() is not null || !Hold()) return;
        threads.Run(() => _ = runAsync(ctx, fn));
    }

    private void run(Context ctx, Action<Context> fn)
    {
        try
        {
            // Check context again before executing
            if (ctx.Err() is null) fn(ctx);
        }
        catch (Exception ex)
        {
            report(ctx, ex);
        }
        finally
        {
            Drop();
        }
    }

    private async Task runAsync(Context ctx, Func<Context, Task> fn)
    {
        try
        {
            if (ctx.Err() is null) await fn(ctx).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            report(ctx, ex);
        }
        finally
        {
            Drop();
        }
    }

    private void report(Context ctx, Exception ex)
    {
        if (ex is OperationCanceledException && ctx.Err() is not null) return;
        onError(ex);
    }

    /// <summary>
    /// Wait waits for all active tasks to complete.
    /// It does not prevent new tasks from being enqueued while waiting.
    /// </summary>
    public void Wait() => done.Wait();

    public void Close()
    {
        lock (mu) closed = true;
        done.Wait();
        threads.Close();
    }
}

/// <summary>
/// Work that starts a while after it was last asked for. Go cancels a goroutine that sleeps, and starts another; here one
/// timer is set again. The queue counts the work from when it is asked for.
/// </summary>
internal sealed class DebouncedTask : IDisposable
{
    private readonly BackgroundQueue queue;
    private readonly TimeProvider time;
    private readonly Action work;
    private readonly ITimer timer;
    private readonly Lock mu = new();
    private bool isScheduled;
    private long due;

    internal DebouncedTask(BackgroundQueue queue, TimeProvider time, Action work)
    {
        this.queue = queue;
        this.time = time;
        this.work = work;
        timer = time.CreateTimer(static task => ((DebouncedTask)task!).fire(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <returns>Whether it was already waiting, and now waits longer.</returns>
    internal bool Schedule(TimeSpan delay)
    {
        lock (mu)
        {
            bool wasScheduled = isScheduled;
            if (!isScheduled && !queue.Hold()) return false;
            isScheduled = true;
            due = time.GetTimestamp() + (long)(delay.TotalSeconds * time.TimestampFrequency);
            timer.Change(delay, Timeout.InfiniteTimeSpan);
            return wasScheduled;
        }
    }

    /// <returns>Whether it was waiting. Work that has started goes on.</returns>
    internal bool Cancel()
    {
        lock (mu)
        {
            if (!isScheduled) return false;
            isScheduled = false;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        queue.Drop();
        return true;
    }

    private void fire()
    {
        lock (mu)
        {
            if (!isScheduled) return;
            // The timer had fired already when it was set again; or it is a little early.
            long remaining = due - time.GetTimestamp();
            if (remaining > 0)
            {
                timer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining * 1000.0 / time.TimestampFrequency)), Timeout.InfiniteTimeSpan);
                return;
            }
            isScheduled = false;
        }
        queue.Enqueue(Context.Background, _ => work());
        queue.Drop();
    }

    public void Dispose()
    {
        Cancel();
        timer.Dispose();
    }
}
