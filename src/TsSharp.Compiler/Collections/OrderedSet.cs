// Ported from TypeScript v7.1.2: tsc/internal/collections/ordered_set.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Collections;

/// <summary>Go: unit value <c>struct{}</c> used as the value type of sets.</summary>
public readonly record struct Unit;

/// <summary>An insertion-ordered set (Go: <c>collections.OrderedSet[T]</c>), backed by <see cref="OrderedMap{K, V}"/>.</summary>
public sealed class OrderedSet<T> where T : notnull
{
    internal readonly OrderedMap<T, Unit> _m;

    public OrderedSet()
    {
        _m = new OrderedMap<T, Unit>();
    }

    /// <summary>Go: <c>NewOrderedSetWithSizeHint</c>.</summary>
    public OrderedSet(int hint)
    {
        _m = new OrderedMap<T, Unit>(hint);
    }

    private OrderedSet(OrderedMap<T, Unit> m)
    {
        _m = m;
    }

    /// <summary>Adds a value to the set.</summary>
    public void Add(T value) => _m.Set(value, default);

    /// <summary>Returns true if the set contains the value.</summary>
    public bool Has(T value) => _m.Has(value);

    /// <summary>Removes a value from the set.</summary>
    public bool Delete(T value) => _m.Delete(value).ok;

    /// <summary>Returns the values in insertion order.</summary>
    public OrderedMap<T, Unit>.KeyEnumerable Values() => _m.Keys();

    /// <summary>The values in insertion order, as a span (do not mutate the set while holding it).</summary>
    public ReadOnlySpan<T> ValuesSpan => _m.KeysSpan;

    /// <summary>Removes all elements; the allocated space is reused.</summary>
    public void Clear() => _m.Clear();

    /// <summary>The number of elements in the set.</summary>
    public int Size() => _m.Count;

    /// <summary>Returns a shallow copy of the set.</summary>
    public OrderedSet<T> Clone() => new(_m.CloneInternal());
}

public static partial class CollectionsUtil
{
    /// <summary>Creates a new OrderedSet with a hint for the number of elements it will contain.</summary>
    public static OrderedSet<T> NewOrderedSetWithSizeHint<T>(int hint) where T : notnull => new(hint);
}
