// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/interfaces.go, entry.go, cloneablemap.go, util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

// Usage: the types have Go's short names, two of which (SyncMap, Map) also exist elsewhere. A file that needs both
// writes `using Dirty = TsSharp.Projects.Dirty;` and then `Dirty.SyncMap<K, V>`, which also reads like the Go source.
namespace TsSharp.Projects.Dirty;

/// <summary>Go: <c>dirty.Cloneable[T]</c>.</summary>
public interface Cloneable<T>
{
    T Clone();
}

/// <summary>A value that is cloned before its first change, so that the original can stay in an older snapshot.</summary>
public interface Value<T> where T : class
{
    /// <summary>Null if the value was deleted.</summary>
    T? Value();
    T? Original();
    bool Dirty();
    void Change(Action<T> apply);
    bool ChangeIf(Func<T, bool> cond, Action<T> apply);
    void Delete();
    void Locked(Action<Value<T>> fn);
}

/// <summary>Go: <c>dirty.CloneableMap[K, V]</c>, a map that can be a value of the maps of this package.</summary>
public sealed class CloneableMap<K, V> : Dictionary<K, V>, Cloneable<CloneableMap<K, V>> where K : notnull
{
    public CloneableMap()
    {
    }

    private CloneableMap(CloneableMap<K, V> other) : base(other)
    {
    }

    public CloneableMap<K, V> Clone() => new(this);
}

public static class DirtyUtil
{
    /// <summary>The map of <paramref name="dirty"/>, or if it has none yet, a copy of the one of <paramref name="original"/>.</summary>
    public static Dictionary<K, V> CloneMapIfNil<K, V, T>(T dirty, T? original, Func<T, Dictionary<K, V>?> getMap) where K : notnull where T : class
    {
        var dirtyMap = getMap(dirty);
        if (dirtyMap == null)
        {
            var originalMap = original == null ? null : getMap(original);
            return originalMap == null ? [] : new Dictionary<K, V>(originalMap);
        }
        return dirtyMap;
    }
}
