// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/syncmap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;

namespace TsSharp.Projects.Dirty;

/// <summary>
/// An entry of a <see cref="SyncMap{K, V}"/>. Its methods take the lock of the entry; inside of <see cref="Locked"/>, use
/// the value that is passed.
/// </summary>
public sealed class SyncMapEntry<K, V> : Value<V> where K : notnull where V : class, Cloneable<V>
{
    private sealed class LockedEntry(SyncMapEntry<K, V> e) : Value<V>
    {
        public V? Value() => e.valueLocked();

        public V? Original() => e.original;

        public bool Dirty() => e.dirty;

        public void Change(Action<V> apply) => e.changeLocked(apply);

        public bool ChangeIf(Func<V, bool> cond, Action<V> apply)
        {
            if (cond(e.valueLocked()!))
            {
                e.changeLocked(apply);
                return true;
            }
            return false;
        }

        public void Delete() => e.deleteLocked();

        public void Locked(Action<Value<V>> fn) => fn(this);
    }

    private readonly SyncMap<K, V> m;
    internal readonly Lock mu = new();
    private readonly K key;
    internal readonly V? original;
    internal V? value;
    internal bool dirty;
    internal bool delete;

    /// <summary>
    /// proxyFor is set when this entry loses a race to become the dirty entry
    /// for a value. Since two goroutines hold a reference to two entries that
    /// may try to mutate the same underlying value, all mutations are routed
    /// through the one that actually exists in the dirty map.
    /// </summary>
    internal SyncMapEntry<K, V>? proxyFor;

    internal SyncMapEntry(SyncMap<K, V> m, K key, V? original, V? value, bool dirty, bool delete)
    {
        this.m = m;
        this.key = key;
        this.original = original;
        this.value = value;
        this.dirty = dirty;
        this.delete = delete;
    }

    public K Key() => key;

    public V? Original() => original;

    public V? Value()
    {
        lock (mu)
        {
            return proxyFor != null ? proxyFor.Value() : valueLocked();
        }
    }

    private V? valueLocked() => delete ? null : value;

    public bool Dirty()
    {
        lock (mu)
        {
            return proxyFor != null ? proxyFor.Dirty() : dirty;
        }
    }

    public void Locked(Action<Value<V>> fn)
    {
        lock (mu)
        {
            if (proxyFor != null)
            {
                proxyFor.Locked(fn);
                return;
            }
            fn(new LockedEntry(this));
        }
    }

    public void Change(Action<V> apply)
    {
        lock (mu)
        {
            if (proxyFor != null)
            {
                proxyFor.Change(apply);
                return;
            }
            changeLocked(apply);
        }
    }

    private void changeLocked(Action<V> apply)
    {
        if (dirty)
        {
            apply(value!);
            return;
        }

        var (entry, loaded) = m.dirty.LoadOrStore(key, this);
        if (!loaded)
        {
            value = value!.Clone();
            dirty = true;
            apply(value);
            return;
        }
        lock (entry.mu)
        {
            if (!entry.dirty)
            {
                entry.value = entry.value!.Clone();
                entry.dirty = true;
            }
            proxyFor = entry;
            value = entry.value;
            dirty = true;
            delete = entry.delete;
            apply(entry.value!);
        }
    }

    public bool ChangeIf(Func<V, bool> cond, Action<V> apply)
    {
        lock (mu)
        {
            if (proxyFor != null)
            {
                return proxyFor.ChangeIf(cond, apply);
            }

            if (cond(value!))
            {
                changeLocked(apply);
                return true;
            }
            return false;
        }
    }

    public void Delete()
    {
        lock (mu)
        {
            if (proxyFor != null)
            {
                proxyFor.Delete();
                return;
            }

            if (dirty)
            {
                delete = true;
                return;
            }
            var (entry, loaded) = m.dirty.LoadOrStore(key, this);
            if (loaded)
            {
                lock (entry.mu)
                {
                    delete = true;
                }
            }
            else
            {
                entry.delete = true;
            }
        }
    }

    private void deleteLocked()
    {
        if (dirty)
        {
            delete = true;
            return;
        }
        var (entry, loaded) = m.dirty.LoadOrStore(key, this);
        if (!loaded)
        {
            delete = true;
            return;
        }
        lock (entry.mu)
        {
            proxyFor = entry;
            value = entry.value;
            delete = true;
            dirty = entry.dirty;
            entry.delete = true;
        }
    }

    public void DeleteIf(Func<V, bool> cond)
    {
        lock (mu)
        {
            if (proxyFor != null)
            {
                proxyFor.DeleteIf(cond);
                return;
            }
            if (cond(value!))
            {
                deleteLocked();
            }
        }
    }
}

/// <summary>Each hook may be null.</summary>
public struct FinalizationHooks<K, V> where K : notnull
{
    public Action<K, V?>? OnDelete;
    public Action<K, V, V>? OnChange;
    public Action<K, V>? OnAdd;
}

/// <summary>A copy-on-write view of a map for several threads. Each value has its own lock.</summary>
public sealed class SyncMap<K, V>(Dictionary<K, V>? @base) where K : notnull where V : class, Cloneable<V>
{
    private readonly Dictionary<K, V>? @base = @base;
    internal readonly Collections.SyncMap<K, SyncMapEntry<K, V>> dirty = new();

    public (SyncMapEntry<K, V>? entry, bool ok) Load(K key)
    {
        if (dirty.TryLoad(key, out var entry))
        {
            lock (entry.mu)
            {
                return entry.delete ? (null, false) : (entry, true);
            }
        }
        return @base != null && @base.TryGetValue(key, out var val)
            ? (new SyncMapEntry<K, V>(this, key, val, val, dirty: false, delete: false), true)
            : (null, false);
    }

    /// <summary>
    /// LoadClean returns the base value for key without allocating an entry,
    /// provided the key has not been touched in the dirty map. Callers must
    /// fall back to Load when ok is false.
    /// </summary>
    public (V? value, bool ok) LoadClean(K key) =>
        !dirty.TryLoad(key, out _) && @base != null && @base.TryGetValue(key, out var value) ? (value, true) : (null, false);

    public (SyncMapEntry<K, V>? entry, bool loaded) LoadOrStore(K key, V value)
    {
        // Check for existence in the base map first so the sync map access is atomic.
        if (@base != null && @base.TryGetValue(key, out var baseValue))
        {
            if (this.dirty.TryLoad(key, out var dirty))
            {
                lock (dirty.mu)
                {
                    return dirty.delete ? (null, false) : (dirty, true);
                }
            }
            return (new SyncMapEntry<K, V>(this, key, baseValue, baseValue, dirty: false, delete: false), true);
        }
        var (entry, loaded) = this.dirty.LoadOrStore(key, new SyncMapEntry<K, V>(this, key, null, value, dirty: true, delete: false));
        if (loaded)
        {
            lock (entry.mu)
            {
                if (entry.delete)
                {
                    return (null, false);
                }
            }
        }
        return (entry, loaded);
    }

    public void Delete(K key)
    {
        var original = @base != null && @base.TryGetValue(key, out var value) ? value : null;
        var (entry, loaded) = dirty.LoadOrStore(key, new SyncMapEntry<K, V>(this, key, original, null, dirty: false, delete: true));
        if (loaded)
        {
            entry.Delete();
        }
    }

    /// <summary>
    /// Calls <paramref name="fn"/> with every entry until it returns false.
    /// DIVERGENCE: see <see cref="Map{K, V}.Range"/>.
    /// </summary>
    public void Range(Func<SyncMapEntry<K, V>, bool> fn)
    {
        var seenInDirty = new HashSet<K>();
        bool goOn = true;
        dirty.Range((key, entry) =>
        {
            seenInDirty.Add(key);
            bool deleted;
            lock (entry.mu)
            {
                deleted = entry.delete;
            }
            return deleted || (goOn = fn(entry));
        });
        if (!goOn || @base == null)
        {
            return;
        }
        foreach (var (key, value) in @base)
        {
            if (seenInDirty.Contains(key))
            {
                continue; // already processed in dirty entries
            }
            if (!fn(new SyncMapEntry<K, V>(this, key, value, value, dirty: false, delete: false)))
            {
                return;
            }
        }
    }

    public (Dictionary<K, V>? result, bool changed) Finalize() => FinalizeWith(default);

    public (Dictionary<K, V>? result, bool changed) FinalizeWith(FinalizationHooks<K, V> hooks)
    {
        Dictionary<K, V>? clone = null;
        dirty.Range((key, entry) =>
        {
            lock (entry.mu)
            {
                if (entry.delete)
                {
                    clone ??= @base == null ? [] : new Dictionary<K, V>(@base);
                    hooks.OnDelete?.Invoke(key, entry.value);
                    clone.Remove(key);
                }
                else if (entry.dirty)
                {
                    clone ??= @base == null ? [] : new Dictionary<K, V>(@base);
                    if (@base != null && @base.ContainsKey(key))
                    {
                        hooks.OnChange?.Invoke(key, entry.original!, entry.value!);
                    }
                    else
                    {
                        hooks.OnAdd?.Invoke(key, entry.value!);
                    }
                    clone[key] = entry.value!;
                }
            }
            return true;
        });
        return (clone ?? @base, clone != null);
    }
}
