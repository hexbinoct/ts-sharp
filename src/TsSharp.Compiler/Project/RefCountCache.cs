// Ported from TypeScript v7.1.2: tsc/internal/project/refcountcache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Threading;
using TsSharp.Collections;

namespace TsSharp.Projects;

public sealed class RefCountCacheOptions
{
    /// <summary>
    /// DisableDeletion prevents entries from being removed from the cache.
    /// Used for testing.
    /// </summary>
    public bool DisableDeletion { get; init; }
}

/// <summary>
/// A cache of values that several snapshots share. The garbage collector cannot tell when the last snapshot that has a
/// value is gone soon enough: a value that no snapshot in use has must not be found again (its text may be large, and
/// there is a new one after every key that the user presses), so uses are counted.
/// </summary>
public class RefCountCache<K, V, AcquireArgs>(RefCountCacheOptions? options, Func<K, AcquireArgs, V> parse) where K : notnull
{
    internal sealed class Entry(int refCount)
    {
        public readonly Lock mu = new();
        public V value = default!;
        public int refCount = refCount;
    }

    public readonly RefCountCacheOptions Options = options ?? new RefCountCacheOptions();
    internal readonly SyncMap<K, Entry> entries = new();

    /// <summary>
    /// Acquire retrieves or creates a cache entry for the given identity and hash.
    /// If an entry exists with matching identity and hash, its refcount is incremented
    /// and the cached value is returned. Otherwise, parse() is called to create the
    /// value, which is stored and returned with refcount 1.
    ///
    /// The caller is responsible for calling Deref when done with the value.
    /// </summary>
    public V Acquire(K identity, AcquireArgs acquireArgs)
    {
        var (entry, loaded) = loadOrStoreNewLockedEntry(identity);
        try
        {
            if (!loaded) SetValue(entry, parse(identity, acquireArgs));
            return entry.value;
        }
        catch
        {
            // DIVERGENCE: a Go panic ends the process; here an exception ends only the request, and the next one tries again.
            Undo(identity, entry);
            throw;
        }
        finally
        {
            entry.mu.Exit();
        }
    }

    public bool Has(K identity) => entries.TryLoad(identity, out _);

    /// <summary>
    /// AcquireExisting retrieves an existing entry and increments its reference count.
    /// It returns false without producing a value when no live entry exists.
    ///
    /// The caller is responsible for calling Deref when a value is returned.
    /// </summary>
    public (V? value, bool ok) AcquireExisting(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) return (default, false);
        lock (entry.mu)
        {
            if (entry.refCount <= 0 && !Options.DisableDeletion) return (default, false);
            entry.refCount++;
            return (entry.value, true);
        }
    }

    /// <summary>
    /// AcquireOrError retrieves an existing entry (incrementing its refcount) or produces a new one via
    /// produce. If produce returns an error, no entry is stored and the error is returned, so callers can
    /// cache only successful results. produce runs while holding the new entry's lock, so concurrent
    /// acquisitions of the same identity that miss serialize on it.
    ///
    /// The caller is responsible for calling Deref when a value is returned without error.
    /// </summary>
    public (V value, Exception? err) AcquireOrError(K identity, Func<(V value, Exception? err)> produce)
    {
        var (entry, loaded) = loadOrStoreNewLockedEntry(identity);
        try
        {
            if (loaded) return (entry.value, null);
            var (value, err) = produce();
            if (err is not null)
            {
                // Undo the speculative entry so failures are not cached.
                Undo(identity, entry);
                return (value, err);
            }
            SetValue(entry, value);
            return (value, null);
        }
        catch
        {
            Undo(identity, entry);
            throw;
        }
        finally
        {
            entry.mu.Exit();
        }
    }

    /// <summary>For a value that knows its entry.</summary>
    private protected virtual void SetValue(Entry entry, V value) => entry.value = value;

    /// <summary>
    /// <see cref="Ref(K)"/> and <see cref="Deref"/> of an entry that is known already: with a program of thousands of files, finding them
    /// with each letter that the user types takes longer than all the rest. False if it is not in the cache any more.
    /// </summary>
    private protected static bool TryRef(Entry entry)
    {
        lock (entry.mu)
        {
            if (entry.refCount <= 0) return false;
            entry.refCount++;
            return true;
        }
    }

    private protected static bool TryDerefShared(Entry entry)
    {
        lock (entry.mu)
        {
            if (entry.refCount <= 1) return false;
            entry.refCount--;
            return true;
        }
    }

    private void Undo(K identity, Entry entry)
    {
        entry.refCount = 0;
        entries.Delete(identity);
    }

    /// <summary>
    /// Ref increments the reference count for an existing entry.
    /// Throws if the entry does not exist.
    /// </summary>
    public void Ref(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) throw new InvalidOperationException("cache entry not found");
        lock (entry.mu)
        {
            if (entry.refCount <= 0 && !Options.DisableDeletion)
            {
                // Entry was deleted while we were acquiring the lock
                var (newEntry, _) = loadOrStoreNewLockedEntry(identity);
                SetValue(newEntry, entry.value);
                newEntry.mu.Exit();
                return;
            }
            entry.refCount++;
        }
    }

    /// <summary>
    /// Deref decrements the reference count for an entry.
    /// When the refcount reaches zero, the entry is removed from the cache
    /// (unless DisableDeletion is set).
    /// </summary>
    public void Deref(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) return;
        lock (entry.mu)
        {
            entry.refCount--;
            if (entry.refCount <= 0 && !Options.DisableDeletion) entries.Delete(identity);
        }
    }

    /// <summary>
    /// loadOrStoreNewLockedEntry loads an existing entry or creates a new one.
    /// The returned entry's mutex is locked and its refCount is incremented
    /// (or initialized to 1 in the case of a new entry).
    /// </summary>
    private (Entry entry, bool loaded) loadOrStoreNewLockedEntry(K key)
    {
        while (true)
        {
            // PERF: Go makes the new entry first.
            if (!entries.TryLoad(key, out var existing))
            {
                var entry = new Entry(refCount: 1);
                entry.mu.Enter();
                (existing, bool loaded) = entries.LoadOrStore(key, entry);
                if (!loaded) return (entry, false);
                entry.mu.Exit();
            }
            existing.mu.Enter();
            if (existing.refCount > 0 || Options.DisableDeletion)
            {
                existing.refCount++;
                return (existing, true);
            }
            // Existing entry was deleted while we were acquiring the lock
            existing.mu.Exit();
        }
    }

    // ---- for tests

    /// <summary>Go tests: <c>cache.entries.Size()</c>.</summary>
    internal int Size => entries.Size();

    /// <summary>The number of uses, or null if there is no entry.</summary>
    internal int? RefCount(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) return null;
        lock (entry.mu) return entry.refCount;
    }

    internal System.Collections.Generic.IEnumerable<K> Keys => entries.Keys();
}
