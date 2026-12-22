// Ported from TypeScript v7.1.2: tsc/internal/execute/build/parseCache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>parseCacheEntry[V]</c>.</summary>
internal sealed class parseCacheEntry<V>
{
    internal V value;
    // Go: sync.Mutex. Monitor, since the entry is locked before it is published and unlocked on another path.
    internal readonly object mu = new();
}

/// <summary>Go: <c>parseCache[K, V]</c>.</summary>
internal sealed class parseCache<K, V>
{
    private SyncMap<K, parseCacheEntry<V>> entries = new();

    internal V loadOrStore(K key, Func<K, V> parse, bool allowZero)
    {
        var newEntry = new parseCacheEntry<V>();
        var ownEntry = newEntry;
        Monitor.Enter(ownEntry.mu);
        try
        {
            var (entry, loaded) = entries.LoadOrStore(key, newEntry);
            if (loaded)
            {
                Monitor.Enter(entry.mu);
                try
                {
                    if (allowZero || !EqualityComparer<V>.Default.Equals(entry.value, default))
                    {
                        return entry.value;
                    }
                    newEntry = entry;
                    newEntry.value = parse(key);
                    return newEntry.value;
                }
                finally
                {
                    Monitor.Exit(entry.mu);
                }
            }
            newEntry.value = parse(key);
            return newEntry.value;
        }
        finally
        {
            Monitor.Exit(ownEntry.mu);
        }
    }

    internal void store(K key, V value) => entries.Store(key, new parseCacheEntry<V> { value = value });

    internal void delete(K key) => entries.Delete(key);

    internal void reset() => entries = new SyncMap<K, parseCacheEntry<V>>();
}
