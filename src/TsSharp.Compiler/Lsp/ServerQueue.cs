// Ported from TypeScript v7.1.2: tsc/internal/lsp/dynamic_queue.go (redesigned)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace TsSharp.Lsp;

/// <summary>
/// A queue without a limit between threads of the server. Its readers are threads of their own that wait here. (A
/// <c>System.Threading.Channels.Channel</c> resumes its reader through the thread pool, where it would have to wait behind the
/// thousands of files that are parsed while a project loads.)
/// </summary>
internal sealed class ServerQueue<T>
{
    private readonly Queue<T> _items = new();
    private bool _isClosed;

    /// <summary>Never waits. Returns false if the queue is closed.</summary>
    public bool Put(T item)
    {
        lock (_items)
        {
            if (_isClosed) return false;
            _items.Enqueue(item);
            Monitor.Pulse(_items);
            return true;
        }
    }

    /// <summary>Waits for an item. Returns false when the queue is closed and all items have been taken.</summary>
    public bool Get([MaybeNullWhen(false)] out T item)
    {
        lock (_items)
        {
            while (_items.Count == 0)
            {
                if (_isClosed)
                {
                    item = default;
                    return false;
                }
                Monitor.Wait(_items);
            }
            item = _items.Dequeue();
            return true;
        }
    }

    /// <param name="dropsItems">Whether nobody will get the items that are still in the queue.</param>
    public void Close(bool dropsItems)
    {
        lock (_items)
        {
            _isClosed = true;
            if (dropsItems) _items.Clear();
            Monitor.PulseAll(_items);
        }
    }
}
