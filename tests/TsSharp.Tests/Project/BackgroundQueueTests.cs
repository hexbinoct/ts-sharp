// Ported from TypeScript v7.1.2: tsc/internal/project/background/queue_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.Projects;
using Xunit;

namespace TsSharp.Tests.Projects;

public sealed class BackgroundQueueTests
{
    private readonly ConcurrentQueue<Exception> _errors = new();

    private BackgroundQueue NewQueue() => new(_errors.Enqueue);

    [Fact]
    public void BasicEnqueue()
    {
        BackgroundQueue q = NewQueue();
        bool executed = false;
        q.Enqueue(Context.Background, _ => executed = true);
        q.Wait();
        Assert.True(executed);
        q.Close();
    }

    [Fact]
    public void MultipleTasksExecution()
    {
        BackgroundQueue q = NewQueue();
        int counter = 0;
        for (int i = 0; i < 10; i++) q.Enqueue(Context.Background, _ => Interlocked.Increment(ref counter));
        q.Wait();
        Assert.Equal(10, counter);
        q.Close();
    }

    [Fact]
    public void NestedEnqueue()
    {
        BackgroundQueue q = NewQueue();
        var executed = new ConcurrentQueue<string>();
        q.Enqueue(Context.Background, ctx =>
        {
            executed.Enqueue("parent");
            q.Enqueue(ctx, _ => executed.Enqueue("child"));
        });
        q.Wait();
        Assert.Equal(["parent", "child"], executed);
        q.Close();
    }

    [Fact]
    public void ClosedQueueRejectsNewTasks()
    {
        BackgroundQueue q = NewQueue();
        q.Close();
        bool executed = false;
        q.Enqueue(Context.Background, _ => executed = true);
        q.EnqueueInOrder(Context.Background, _ => executed = true);
        q.EnqueueAsync(Context.Background, _ =>
        {
            executed = true;
            return Task.CompletedTask;
        });
        q.Wait();
        Assert.False(executed, "Task should not execute after queue is closed");
    }

    [Fact]
    public async Task CloseWaitsForActiveTasks()
    {
        BackgroundQueue q = NewQueue();
        var started = new TaskCompletionSource();
        using var finish = new SemaphoreSlim(0);
        CancellationToken token = TestContext.Current.CancellationToken;
        q.Enqueue(Context.Background, _ =>
        {
            started.SetResult();
            finish.Wait(token);
        });
        await started.Task;
        Task closed = Task.Run(q.Close, token);
        await Task.Delay(50, token);
        Assert.False(closed.IsCompleted, "Close returned before the active task completed");
        finish.Release();
        await closed;
    }

    [Fact]
    public void TasksInOrderDoNotOverlap()
    {
        BackgroundQueue q = NewQueue();
        var executed = new ConcurrentQueue<int>();
        int running = 0;
        bool overlapped = false;
        for (int i = 0; i < 200; i++)
        {
            int number = i;
            q.EnqueueInOrder(Context.Background, _ =>
            {
                if (Interlocked.Increment(ref running) != 1) overlapped = true;
                executed.Enqueue(number);
                Interlocked.Decrement(ref running);
            });
        }
        q.Wait();
        Assert.False(overlapped);
        Assert.Equal(System.Linq.Enumerable.Range(0, 200), executed);
        q.Close();
    }

    [Fact]
    public void AnErrorIsReportedAndEndsOnlyItsTask()
    {
        BackgroundQueue q = NewQueue();
        bool executed = false;
        q.EnqueueInOrder(Context.Background, _ => throw new InvalidOperationException("one"));
        q.EnqueueInOrder(Context.Background, _ => executed = true);
        q.EnqueueAsync(Context.Background, async _ =>
        {
            await Task.Yield();
            throw new InvalidOperationException("two");
        });
        q.Wait();
        Assert.True(executed);
        Assert.Equal(2, _errors.Count);
        q.Close();
    }
}
