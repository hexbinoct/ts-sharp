// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace TsSharp.Lsp;

/// <summary>
/// Runs work as Go's <c>go</c> statement does: at once, however much work is waiting for something already. Each piece of work
/// has a thread with a large stack, because the checker recurses deeply. A thread that is done waits for more work for a
/// while. The thread pool would do neither: it has a fixed stack size, and starts more threads only after a delay.
/// </summary>
internal sealed class RequestThreads(TimeSpan idleTimeout)
{
    /// <summary>What the command line gives its main thread. Only address space, until it is used.</summary>
    internal const int StackSize = 256 << 20;

    private readonly Lock _lock = new();

    /// <summary>The last one is the one that worked last: its stack is most likely still in the caches.</summary>
    private readonly List<Worker> _idle = [];
    private int _threads;
    private int _busy;
    private bool _isClosed;

    /// <summary>The number of threads, for tests.</summary>
    internal int ThreadCount
    {
        get
        {
            lock (_lock) return _threads;
        }
    }

    internal int BusyCount
    {
        get
        {
            lock (_lock) return _busy;
        }
    }

    /// <param name="work">Must not throw.</param>
    public void Run(Action work)
    {
        Worker? worker = null;
        lock (_lock)
        {
            _busy++;
            if (_idle.Count > 0)
            {
                worker = _idle[^1];
                _idle.RemoveAt(_idle.Count - 1);
            }
            else _threads++;
        }
        if (worker is not null)
        {
            worker.Work = work;
            worker.HasWork.Release();
            return;
        }
        worker = new Worker { Work = work };
        new Thread(() => Loop(worker), StackSize) { IsBackground = true, Name = "request" }.Start();
    }

    /// <summary>Lets the threads end as soon as they have no work.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _isClosed = true;
            _threads -= _idle.Count;
            foreach (Worker worker in _idle) worker.HasWork.Release();
            _idle.Clear();
        }
    }

    /// <summary>In a method of its own, so that a thread without work does not keep a program alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunWork(Worker self)
    {
        Action work = self.Work!;
        self.Work = null;
        work();
    }

    private void Loop(Worker self)
    {
        while (true)
        {
            if (self.Work is null) return; // Closed.
            RunWork(self);
            lock (_lock)
            {
                _busy--;
                if (_isClosed)
                {
                    _threads--;
                    return;
                }
                _idle.Add(self);
            }
            if (self.HasWork.Wait(idleTimeout)) continue;
            lock (_lock)
            {
                if (_idle.Remove(self))
                {
                    _threads--;
                    return;
                }
            }
            // It got work at the last moment, or was closed.
            self.HasWork.Wait();
        }
    }

    private sealed class Worker
    {
        public readonly SemaphoreSlim HasWork = new(0);
        public Action? Work;
    }
}
