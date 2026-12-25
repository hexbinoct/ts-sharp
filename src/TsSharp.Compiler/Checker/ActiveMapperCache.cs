// C#-only: the cache of an active mapper (Go: an element of Checker.activeTypeMappersCaches, a clearableMap[*Type]).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.Checking;

/// <summary>
/// The instantiations of types with one mapper while that mapper is active. It is filled and cleared millions of times, and
/// in most of its lives it holds a handful of types. As a hash table it keeps the size of its largest life (3,000 slots on
/// average in type-fest), so each lookup is a cache miss. So the first types are in a list: the ids lie next to each other,
/// and a vectorized search reads eight of them at once. Only a cache that outgrows the list moves to the hash table.
/// </summary>
/// <remarks>Like <see cref="clearableMap{V}"/> a struct: it is used by reference in its array.</remarks>
internal struct activeMapperCache
{
    private static readonly int listMax = Proto.CacheList ? 64 : -1;

    private uint[] ids;
    private Type[] types; // exactly a Type[]
    private int count; // of the list; listMax + 1 if the types are in the table
    private clearableMap<Type> table;

    /// <summary>The cached type, or null.</summary>
    internal readonly Type get(Type t, TypeAlias alias)
    {
        if (alias != null || count > listMax)
        {
            return table.get(CheckerUtil.getActiveMapperCacheKey(t, alias)).Item1;
        }
        // From the end: if a type was added twice (it was reached again while it was instantiated), the last one counts.
        var index = new ReadOnlySpan<uint>(ids, 0, count).LastIndexOf(t.id);
        return index < 0 ? null : types[index];
    }

    internal void set(Type t, TypeAlias alias, Type result)
    {
        if (alias == null && count < listMax)
        {
            if (ids == null || count == ids.Length)
            {
                var capacity = ids == null ? 8 : ids.Length * 2;
                Array.Resize(ref ids, capacity);
                Array.Resize(ref types, capacity);
            }
            ids[count] = t.id;
            // SAFETY: types is as long as ids, whose bounds were just checked, and exactly a Type[], so the store needs no check.
            Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(types), count) = result;
            count++;
            return;
        }
        if (alias == null && listMax > 0 && count == listMax)
        {
            for (var i = 0; i < listMax; i++)
            {
                table.set(CheckerUtil.getActiveMapperCacheKey(ids[i]), types[i]);
            }
            count = listMax + 1;
        }
        table.set(CheckerUtil.getActiveMapperCacheKey(t, alias), result);
    }

    // The types stay in the list, they live as long as the checker.
    internal void clear()
    {
        count = 0;
        table.clear();
    }
}
