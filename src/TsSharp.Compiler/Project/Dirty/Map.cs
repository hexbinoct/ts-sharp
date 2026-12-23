// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/map.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Projects.Dirty;

/// <summary>
/// An entry of a <see cref="Map{K, V}"/>. Reading an unchanged value makes a new entry each time; it becomes part of the
/// map with its first change.
/// </summary>
public sealed class MapEntry<K, V> : Value<V> where K : notnull where V : class, Cloneable<V>
{
    private readonly Map<K, V> m;
    private readonly K key;
    private readonly V? original;
    internal V value;
    private bool dirty;
    internal bool delete;

    internal MapEntry(Map<K, V> m, K key, V? original, V value, bool dirty)
    {
        this.m = m;
        this.key = key;
        this.original = original;
        this.value = value;
        this.dirty = dirty;
    }

    public K Key() => key;

    public V? Original() => original;

    public V? Value() => delete ? null : value;

    public bool Dirty() => dirty;

    public void Change(Action<V> apply)
    {
        if (delete)
        {
            throw new InvalidOperationException("tried to change a deleted entry");
        }
        if (!dirty)
        {
            value = value.Clone();
            dirty = true;
            m.dirty[key] = this;
        }
        apply(value);
    }

    public void Replace(V newValue)
    {
        if (delete)
        {
            throw new InvalidOperationException("tried to change a deleted entry");
        }
        if (!dirty)
        {
            dirty = true;
            m.dirty[key] = this;
        }
        value = newValue;
    }

    public bool ChangeIf(Func<V, bool> cond, Action<V> apply)
    {
        if (cond(Value()!))
        {
            Change(apply);
            return true;
        }
        return false;
    }

    public void Delete()
    {
        if (!dirty)
        {
            m.dirty[key] = this;
        }
        delete = true;
    }

    public void Locked(Action<Value<V>> fn) => fn(this);
}

/// <summary>
/// A copy-on-write view of a map: the values that change are cloned, and <see cref="Finalize"/> copies the map itself
/// only if one did. For one thread; see <see cref="SyncMap{K, V}"/> for several.
/// </summary>
public sealed class Map<K, V>(Dictionary<K, V>? @base) where K : notnull where V : class, Cloneable<V>
{
    private Dictionary<K, V>? @base = @base;
    internal Dictionary<K, MapEntry<K, V>> dirty = [];

    public (MapEntry<K, V>? entry, bool ok) Get(K key)
    {
        if (dirty.TryGetValue(key, out var entry))
        {
            return entry.delete ? (null, false) : (entry, true);
        }
        return @base != null && @base.TryGetValue(key, out var value)
            ? (new MapEntry<K, V>(this, key, value, value, dirty: false), true)
            : (null, false);
    }

    /// <summary>
    /// Add sets a new entry in the dirty map without checking if it exists
    /// in the base map. The entry added is considered dirty, so it should
    /// be a fresh value, mutable until finalized (i.e., it will not be cloned
    /// before changing if a change is made). If modifying an entry that may
    /// exist in the base map, use `Change` instead.
    /// </summary>
    public void Add(K key, V value) => dirty[key] = new MapEntry<K, V>(this, key, null, value, dirty: true);

    public void Change(K key, Action<V> apply)
    {
        if (Get(key) is (var entry, true))
        {
            entry!.Change(apply);
        }
        else
        {
            throw new InvalidOperationException("tried to change a non-existent entry");
        }
    }

    public bool TryDelete(K key)
    {
        if (Get(key) is (var entry, true))
        {
            entry!.Delete();
            return true;
        }
        return false;
    }

    public void Delete(K key)
    {
        if (!TryDelete(key))
        {
            throw new InvalidOperationException("tried to delete a non-existent entry");
        }
    }

    /// <summary>
    /// Calls <paramref name="fn"/> with every entry until it returns false. It may change, add and delete entries; whether
    /// an added one is visited is unspecified, as in Go.
    /// DIVERGENCE: if a changed entry ends the walk, Go still goes on with the unchanged ones. Its callers do not want
    /// that, and which entries it affects is random there.
    /// </summary>
    public void Range(Func<MapEntry<K, V>, bool> fn)
    {
        // Go may add to a map while ranging over it, .NET may not.
        MapEntry<K, V>[] changed = [.. dirty.Values];
        var @base = this.@base;
        foreach (var entry in changed)
        {
            if (!entry.delete && !fn(entry))
            {
                return;
            }
        }
        if (@base == null)
        {
            return;
        }
        var seenInDirty = new HashSet<K>(changed.Length);
        foreach (var entry in changed)
        {
            seenInDirty.Add(entry.Key());
        }
        foreach (var (key, value) in @base)
        {
            if (seenInDirty.Contains(key))
            {
                continue; // already processed in dirty entries
            }
            if (!fn(new MapEntry<K, V>(this, key, value, value, dirty: false)))
            {
                return;
            }
        }
    }

    public void Clear()
    {
        dirty = [];
        @base = [];
    }

    public (Dictionary<K, V>? result, bool changed) Finalize()
    {
        if (dirty.Count == 0)
        {
            return (@base, false); // no changes, return base map
        }
        var result = @base == null ? new Dictionary<K, V>(dirty.Count) : new Dictionary<K, V>(@base);
        foreach (var (key, entry) in dirty)
        {
            if (entry.delete)
            {
                result.Remove(key);
            }
            else
            {
                result[key] = entry.value;
            }
        }
        return (result, true);
    }
}
