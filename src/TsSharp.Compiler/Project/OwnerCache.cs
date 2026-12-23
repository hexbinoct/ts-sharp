// Ported from TypeScript v7.1.2: tsc/internal/project/ownercache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;

namespace TsSharp.Projects;

/// <summary>
/// OwnerCache is like RefCountCache, but each entry tracks the set of its
/// owners instead of a count. We use this to associate extended config cache
/// entries with each snapshot that contains them, since the same config can
/// be Acquired multiple times during config parsing while only appearing once in
/// the ParsedCommandLine's list of extended files. When updating this code, check
/// if the same changes should be made to RefCountCache as well.
/// </summary>
public class OwnerCache<K, V, LoadArgs>(Func<K, LoadArgs, V> parse, Func<K, V, LoadArgs, bool>? isExpired) where K : notnull
{
    internal sealed class Entry
    {
        public readonly Lock mu = new();
        public V value = default!;
        public readonly HashSet<ulong> owners = [];
    }

    internal readonly SyncMap<K, Entry> entries = new();

    public V LoadAndAcquire(K identity, ulong owner, LoadArgs loadArgs)
    {
        var (entry, loaded) = loadOrStoreLockedEntry(identity);
        try
        {
            if (!loaded || isExpired is not null && isExpired(identity, entry.value, loadArgs)) entry.value = parse(identity, loadArgs);
            entry.owners.Add(owner);
            return entry.value;
        }
        catch
        {
            // DIVERGENCE: a Go panic ends the process.
            if (!loaded) entries.Delete(identity);
            throw;
        }
        finally
        {
            entry.mu.Exit();
        }
    }

    public void Acquire(K identity, ulong owner, V value)
    {
        var (entry, loaded) = loadOrStoreLockedEntry(identity);
        if (!loaded) entry.value = value;
        entry.owners.Add(owner);
        entry.mu.Exit();
    }

    /// <summary>
    /// AddOwner adds an owner to an existing live entry. The entry must exist
    /// and have at least one current owner; callers must ensure the entry is
    /// kept alive (e.g. via snapshot ref counting).
    /// </summary>
    public void AddOwner(K identity, ulong owner)
    {
        if (!entries.TryLoad(identity, out var entry)) throw new InvalidOperationException("OwnerCache.AddOwner: entry not found");
        lock (entry.mu)
        {
            if (entry.owners.Count == 0) throw new InvalidOperationException("OwnerCache.AddOwner: entry has no owners");
            entry.owners.Add(owner);
        }
    }

    public bool Has(K identity) => entries.TryLoad(identity, out _);

    public void Release(K identity, ulong owner)
    {
        if (!entries.TryLoad(identity, out var entry)) return;
        lock (entry.mu)
        {
            entry.owners.Remove(owner);
            if (entry.owners.Count == 0) entries.Delete(identity);
        }
    }

    private (Entry entry, bool loaded) loadOrStoreLockedEntry(K key)
    {
        while (true)
        {
            if (!entries.TryLoad(key, out var existing))
            {
                var entry = new Entry();
                entry.mu.Enter();
                (existing, bool loaded) = entries.LoadOrStore(key, entry);
                if (!loaded) return (entry, false);
                entry.mu.Exit();
            }
            existing.mu.Enter();
            if (existing.owners.Count > 0) return (existing, true);
            existing.mu.Exit();
        }
    }

    // ---- for tests

    internal int Size => entries.Size();

    internal ulong[]? Owners(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) return null;
        lock (entry.mu) return [.. entry.owners];
    }

    internal V? Value(K identity)
    {
        if (!entries.TryLoad(identity, out var entry)) return default;
        lock (entry.mu) return entry.value;
    }
}
