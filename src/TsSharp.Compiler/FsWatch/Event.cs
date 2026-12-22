// Ported from TypeScript v7.1.2: tsc/internal/fswatch/event.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>fswatch.EventKind</c>. EventKind classifies a filesystem change.</summary>
public enum EventKind
{
    Unknown = 0,
    EventUpdate = 1,
    EventDelete = 2,
}

public static class EventKindExtensions
{
    public static string String(this EventKind k) => k switch
    {
        EventKind.EventUpdate => "update",
        EventKind.EventDelete => "delete",
        _ => "unknown",
    };
}

/// <summary>Go: <c>fswatch.Event</c>. Event describes a single filesystem change.</summary>
public struct Event
{
    public EventKind Kind;
    public string Path;
    internal bool includedWatchRoot;
}

/// <summary>Go: <c>eventEntry</c>. eventEntry tracks coalescing state during a debounce batch.</summary>
internal sealed class eventEntry
{
    internal ulong createdSeq;
    internal ulong updatedSeq;
    internal ulong deletedSeq;
    internal bool includedWatchRoot;

    internal bool isDeleted() => deletedSeq > createdSeq && deletedSeq > updatedSeq;

    internal (EventKind kind, bool ok) kindSince(ulong startSeq)
    {
        if (deletedSeq > startSeq)
        {
            if (createdSeq > startSeq && createdSeq < deletedSeq && updatedSeq < deletedSeq)
            {
                return (0, false);
            }
            return (EventKind.EventDelete, true);
        }
        ulong seq = Math.Max(createdSeq, updatedSeq);
        if (seq > startSeq)
        {
            return (EventKind.EventUpdate, true);
        }
        return (0, false);
    }
}

/// <summary>
/// Go: <c>eventList</c>. eventList coalesces filesystem events by path within a debounce window.
///   - create after delete → update (rapid delete+recreate)
///   - getEvents skips entries that were both created and deleted
/// </summary>
internal sealed class eventList
{
    private readonly Lock mu = new();
    private Dictionary<string, eventEntry> entries;
    private Exception err;
    private ulong seq;

    /// <summary>
    /// create records a new-file event for path. Both create and update produce EventUpdate externally; sequence state
    /// tracks coalescing (create+delete within a batch cancels out).
    /// </summary>
    internal void create(string path)
    {
        lock (mu)
        {
            ulong s = nextSeqLocked();
            createLocked(path, s);
        }
    }

    internal void createAt(string path, ulong s)
    {
        lock (mu)
        {
            advanceSeqLocked(s);
            createLocked(path, s);
        }
    }

    private void createLocked(string path, ulong s)
    {
        var entry = getOrCreate(path);
        if (entry.isDeleted())
        {
            // Rapid delete+recreate: clear both flags so the entry
            // emits EventUpdate (the default for non-deleted entries).
            // https://github.com/parcel-bundler/watcher/issues/72
            entry.deletedSeq = 0;
            entry.createdSeq = 0;
            entry.updatedSeq = s;
        }
        else
        {
            entry.createdSeq = s;
        }
    }

    /// <summary>update records an update event for path.</summary>
    internal void update(string path)
    {
        lock (mu)
        {
            ulong s = nextSeqLocked();
            updateLocked(path, s);
        }
    }

    internal void updateAt(string path, ulong s)
    {
        lock (mu)
        {
            advanceSeqLocked(s);
            updateLocked(path, s);
        }
    }

    internal void updateWatchRootAt(string path, ulong s)
    {
        lock (mu)
        {
            advanceSeqLocked(s);
            updateLocked(path, s);
            getOrCreate(path).includedWatchRoot = true;
        }
    }

    private void updateLocked(string path, ulong s) => getOrCreate(path).updatedSeq = s;

    /// <summary>remove records a delete event for path.</summary>
    internal void remove(string path)
    {
        lock (mu)
        {
            ulong s = nextSeqLocked();
            removeLocked(path, s);
        }
    }

    internal ulong removeAndGetSequence(string path)
    {
        lock (mu)
        {
            ulong s = nextSeqLocked();
            removeLocked(path, s);
            return s;
        }
    }

    internal void removeAt(string path, ulong s)
    {
        lock (mu)
        {
            advanceSeqLocked(s);
            removeLocked(path, s);
        }
    }

    internal void removeWatchRootAt(string path, ulong s)
    {
        lock (mu)
        {
            advanceSeqLocked(s);
            removeLocked(path, s);
            getOrCreate(path).includedWatchRoot = true;
        }
    }

    private void removeLocked(string path, ulong s)
    {
        var entry = getOrCreate(path);
        entry.deletedSeq = s;
    }

    /// <summary>size returns the number of tracked entries (including ones that may cancel out in getEvents).</summary>
    internal int size()
    {
        lock (mu)
        {
            return entries?.Count ?? 0;
        }
    }

    /// <summary>snapshotLocked returns the current set of pending events with create+delete pairs filtered out. Caller must hold el.mu.</summary>
    private List<Event> snapshotLocked() => snapshotSinceLocked(0);

    private List<Event> snapshotSinceLocked(ulong startSeq)
    {
        var @out = new List<Event>(entries?.Count ?? 0);
        if (entries == null)
        {
            return @out;
        }
        foreach (var (path, e) in entries)
        {
            var (kind, ok) = e.kindSince(startSeq);
            if (!ok)
            {
                continue;
            }
            @out.Add(new Event { Kind = kind, Path = path, includedWatchRoot = e.includedWatchRoot });
        }
        return @out;
    }

    /// <summary>getEvents returns a snapshot of events, skipping entries that were both created and deleted. Order is not guaranteed.</summary>
    internal List<Event> getEvents()
    {
        lock (mu)
        {
            return snapshotLocked();
        }
    }

    /// <summary>
    /// drain atomically snapshots all pending events and the stored error, then clears the list. This prevents events
    /// added between a separate getEvents+clear from being silently dropped.
    /// </summary>
    internal (List<Event> events, Exception err) drain()
    {
        lock (mu)
        {
            var @out = snapshotLocked();
            var e = err;
            entries = null;
            err = null;
            return (@out, e);
        }
    }

    internal (List<Event>[] events, Exception err) drainForSequences(ulong[] startSeqs)
    {
        lock (mu)
        {
            var @out = new List<Event>[startSeqs.Length];
            for (int i = 0; i < startSeqs.Length; i++)
            {
                @out[i] = snapshotSinceLocked(startSeqs[i]);
            }
            var e = err;
            entries = null;
            err = null;
            return (@out, e);
        }
    }

    /// <summary>setError stores the first error encountered (later errors are ignored).</summary>
    internal void setError(Exception e)
    {
        lock (mu)
        {
            err ??= e;
        }
    }

    /// <summary>hasError reports whether an error has been recorded.</summary>
    internal bool hasError()
    {
        lock (mu)
        {
            return err != null;
        }
    }

    /// <summary>getError returns the stored error (or nil if none).</summary>
    internal Exception getError()
    {
        lock (mu)
        {
            return err;
        }
    }

    private eventEntry getOrCreate(string path)
    {
        entries ??= new Dictionary<string, eventEntry>(StringComparer.Ordinal);
        if (entries.TryGetValue(path, out var e))
        {
            return e;
        }
        e = new eventEntry();
        entries[path] = e;
        return e;
    }

    internal ulong sequence()
    {
        lock (mu)
        {
            return seq;
        }
    }

    private ulong nextSeqLocked()
    {
        seq++;
        return seq;
    }

    private void advanceSeqLocked(ulong s)
    {
        if (s > seq)
        {
            seq = s;
        }
    }
}
