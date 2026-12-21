// Ported from TypeScript v7.1.2: tsc/internal/collections/set.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Collections;

/// <summary>
/// Go: <c>collections.Set[T]</c> (a <c>map[T]struct{}</c>). Iteration order of <see cref="M"/> is unspecified, as in
/// Go; never let it reach output. Methods that Go allows on a nil receiver are extension methods in
/// <see cref="SetExtensions"/>.
/// </summary>
public sealed class Set<T> where T : notnull
{
    /// <summary>Go: exported field <c>M</c> (nil until first <see cref="Add"/> unless created with a size hint).</summary>
    public HashSet<T>? M;

    public Set()
    {
    }

    /// <summary>Go: <c>NewSetWithSizeHint</c>.</summary>
    public Set(int hint)
    {
        M = new HashSet<T>(hint);
    }

    public void Add(T key)
    {
        M ??= new HashSet<T>();
        M.Add(key);
    }

    public void Delete(T key) => M?.Remove(key);

    /// <summary>Returns true if the key was not already present in the set.</summary>
    public bool AddIfAbsent(T key)
    {
        M ??= new HashSet<T>();
        return M.Add(key);
    }

    /// <summary>Go: <c>(*Set).Union</c>; the receiver must be non-nil unless both sets are empty.</summary>
    public void Union(Set<T>? other)
    {
        if (this.Len() == 0 && other.Len() == 0)
        {
            return;
        }
        if (M is null)
        {
            M = new HashSet<T>(other!.M!);
            return;
        }
        if (other?.M is not null)
        {
            M.UnionWith(other.M);
        }
    }

    /// <summary>Go: <c>(*Set).Equals</c> (receiver must be non-null; see <see cref="SetExtensions.SetEquals{T}"/>).</summary>
    public bool Equals(Set<T>? other) => SetExtensions.SetEquals(this, other);
}

/// <summary>Nil-receiver-safe <see cref="Set{T}"/> methods.</summary>
public static class SetExtensions
{
    public static bool Has<T>(this Set<T>? s, T key) where T : notnull => s?.M is not null && s.M.Contains(key);

    public static int Len<T>(this Set<T>? s) where T : notnull => s?.M?.Count ?? 0;

    /// <summary>Go returns the backing map; iteration order is unspecified.</summary>
    public static HashSet<T>? Keys<T>(this Set<T>? s) where T : notnull => s?.M;

    public static void Clear<T>(this Set<T>? s) where T : notnull => s?.M?.Clear();

    public static Set<T>? Clone<T>(this Set<T>? s) where T : notnull
    {
        if (s is null)
        {
            return null;
        }
        return new Set<T> { M = s.M is null ? null : new HashSet<T>(s.M, s.M.Comparer) };
    }

    public static Set<T>? UnionedWith<T>(this Set<T>? s, Set<T>? other) where T : notnull
    {
        if (s is null && other is null)
        {
            return null;
        }
        Set<T>? result = s.Clone();
        if (other is not null)
        {
            result ??= new Set<T>();
            result.M ??= new HashSet<T>(other.M?.Count ?? 0);
            if (other.M is not null)
            {
                result.M.UnionWith(other.M);
            }
        }
        return result;
    }

    /// <summary>Go: <c>(*Set).Equals</c> — same pointer, or both non-nil with equal key sets.</summary>
    public static bool SetEquals<T>(this Set<T>? s, Set<T>? other) where T : notnull
    {
        if (ReferenceEquals(s, other))
        {
            return true;
        }
        if (s is null || other is null)
        {
            return false;
        }
        int n1 = s.M?.Count ?? 0;
        int n2 = other.M?.Count ?? 0;
        if (n1 != n2)
        {
            return false;
        }
        return n1 == 0 || s.M!.SetEquals(other.M!);
    }

    public static bool IsSubsetOf<T>(this Set<T>? s, Set<T>? other) where T : notnull
    {
        if (s?.M is null)
        {
            return true;
        }
        foreach (T key in s.M)
        {
            if (!other.Has(key))
            {
                return false;
            }
        }
        return true;
    }

    public static bool Intersects<T>(this Set<T>? s, Set<T>? other) where T : notnull
    {
        if (s?.M is null || other is null)
        {
            return false;
        }
        foreach (T key in s.M)
        {
            if (other.Has(key))
            {
                return true;
            }
        }
        return false;
    }
}

public static partial class CollectionsUtil
{
    /// <summary>Creates a new Set with a hint for the number of elements it will contain.</summary>
    public static Set<T> NewSetWithSizeHint<T>(int hint) where T : notnull => new(hint);

    public static Set<T> NewSetFromItems<T>(params ReadOnlySpan<T> items) where T : notnull
    {
        var s = new Set<T>();
        foreach (T item in items)
        {
            s.Add(item);
        }
        return s;
    }
}
