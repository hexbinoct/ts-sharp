// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/mapbuilder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Projects.Dirty;

/// <summary>Changes to a map whose values are built from another type, or are replaced as a whole.</summary>
public sealed class MapBuilder<K, VBase, VBuilder>(Dictionary<K, VBase>? @base, Func<VBase, VBuilder> toBuilder, Func<VBuilder, VBase> build) where K : notnull
{
    private Dictionary<K, VBuilder> dirty = [];
    private HashSet<K>? deleted;

    /// <summary>Unused in Go too.</summary>
    internal readonly Func<VBase, VBuilder> toBuilder = toBuilder;

    public void Set(K key, VBuilder value)
    {
        dirty[key] = value;
        deleted?.Remove(key);
    }

    public void Delete(K key)
    {
        (deleted ??= []).Add(key);
        dirty.Remove(key);
    }

    public void Clear()
    {
        dirty = [];
        deleted = @base == null ? [] : [.. @base.Keys];
    }

    public bool Has(K key) =>
        (deleted == null || !deleted.Contains(key)) &&
        (dirty.ContainsKey(key) || @base != null && @base.ContainsKey(key));

    public Dictionary<K, VBase>? Build()
    {
        if (dirty.Count == 0 && deleted is not { Count: > 0 })
        {
            return @base;
        }
        var result = @base == null ? [] : new Dictionary<K, VBase>(@base);
        if (deleted != null)
        {
            foreach (var key in deleted)
            {
                result.Remove(key);
            }
        }
        foreach (var (key, value) in dirty)
        {
            result[key] = build(value);
        }
        return result;
    }
}
