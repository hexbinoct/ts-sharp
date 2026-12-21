// Ported from TypeScript v7.1.2: tsc/internal/collections/syncset.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Collections;

/// <summary>Go: <c>collections.SyncSet[T]</c>. Iteration order is unspecified, as in Go.</summary>
public sealed class SyncSet<T> where T : notnull
{
    private readonly SyncMap<T, Unit> _m = new();

    public bool Has(T key) => _m.Load(key).ok;

    public void Add(T key) => AddIfAbsent(key);

    /// <summary>Adds the key if absent; returns true if it was not already present.</summary>
    public bool AddIfAbsent(T key) => !_m.LoadOrStore(key, default).loaded;

    public void Delete(T key) => _m.Delete(key);

    public void Range(Func<T, bool> fn) => _m.Range((key, _) => fn(key));

    /// <summary>Returns the approximate number of items in the set.</summary>
    public int Size() => _m.Size();

    public bool IsEmpty() => _m.Size() == 0;

    public T[] ToSlice()
    {
        var arr = new List<T>(_m.Size());
        foreach (T key in _m.Keys())
        {
            arr.Add(key);
        }
        return arr.ToArray();
    }

    public IEnumerable<T> Keys() => _m.Keys();
}
