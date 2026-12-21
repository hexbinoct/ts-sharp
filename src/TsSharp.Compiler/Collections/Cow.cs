// Ported from TypeScript v7.1.2: tsc/internal/collections/cow.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Collections;

/// <summary>
/// A map that defers cloning of an inherited backing map until the first mutation, and supports nested scopes that
/// share the parent's map for reads but get their own clone on write (Go: <c>collections.CopyOnWriteMap[K, V]</c>).
/// <para>
/// Go's type is a value embedded in a struct and <c>EnterScope</c> returns a <c>func()</c> that restores it. Here the
/// map is a class and <see cref="EnterScope"/> returns a <see cref="Scope"/> value whose <see cref="Scope.Restore"/>
/// (or <c>Dispose</c>, for <c>using</c>) puts the saved state back — no closure allocation.
/// </para>
/// </summary>
public sealed class CopyOnWriteMap<K, V> where K : notnull
{
    private Dictionary<K, V>? _m;
    private bool _owned;

    /// <summary>Returns the value for <paramref name="k"/> and whether it was present.</summary>
    public (V value, bool ok) Get(K k)
    {
        if (_m is not null && _m.TryGetValue(k, out V? v))
        {
            return (v, true);
        }
        return (default!, false);
    }

    /// <summary>Reports whether <paramref name="k"/> is in the map.</summary>
    public bool Has(K k) => _m is not null && _m.ContainsKey(k);

    /// <summary>Assigns <paramref name="v"/> to <paramref name="k"/>, cloning the inherited backing map first if necessary.</summary>
    public void Set(K k, V v)
    {
        EnsureOwned();
        _m![k] = v;
    }

    private void EnsureOwned()
    {
        if (_owned)
        {
            return;
        }
        _m = _m is null ? new Dictionary<K, V>() : new Dictionary<K, V>(_m, _m.Comparer);
        _owned = true;
    }

    /// <summary>
    /// Returns a token that restores this map to its current state. While the scope is active, the map shares its
    /// current backing storage with the parent scope; the first mutation clones it.
    /// </summary>
    public Scope EnterScope()
    {
        var saved = new Scope(this, _m, _owned);
        _owned = false;
        return saved;
    }

    /// <summary>The saved state of a <see cref="CopyOnWriteMap{K, V}"/> (Go: the restore closure).</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly CopyOnWriteMap<K, V> _map;
        private readonly Dictionary<K, V>? _m;
        private readonly bool _owned;

        internal Scope(CopyOnWriteMap<K, V> map, Dictionary<K, V>? m, bool owned)
        {
            _map = map;
            _m = m;
            _owned = owned;
        }

        /// <summary>Go: calling the function returned by <c>EnterScope</c>.</summary>
        public void Restore()
        {
            _map._m = _m;
            _map._owned = _owned;
        }

        public void Dispose() => Restore();
    }
}

/// <summary>Go: <c>collections.CopyOnWriteSet[K]</c>.</summary>
public sealed class CopyOnWriteSet<K> where K : notnull
{
    private readonly CopyOnWriteMap<K, Unit> _m = new();

    /// <summary>Reports whether <paramref name="k"/> is in the set.</summary>
    public bool Has(K k) => _m.Get(k).ok;

    /// <summary>Adds <paramref name="k"/> to the set, cloning the inherited backing map first if necessary.</summary>
    public void Add(K k) => _m.Set(k, default);

    /// <summary>Returns a token that restores this set to its current state (see <see cref="CopyOnWriteMap{K, V}.EnterScope"/>).</summary>
    public CopyOnWriteMap<K, Unit>.Scope EnterScope() => _m.EnterScope();
}
