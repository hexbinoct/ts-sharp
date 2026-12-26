// Ported from TypeScript v7.1.2: tsc/internal/checker/utilities.go (orderedSet, temporaryTypeSet, getTemporaryTypeSet,
// releaseTemporaryTypeSet)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.Checking;

/// <summary>
/// Composite type construction often finds an existing interned type. Borrow
/// workspace for normalization, and copy constituents only when publishing a
/// new type. Each recursive construction borrows a separate set.
/// </summary>
/// <remarks>
/// <para>A growable list of types in memory that the checker uses again and again. Functions that build a list of types
/// only to look something up with it (a union, a tuple, an instantiation) borrow one with
/// <see cref="Checker.getTemporaryTypeSet"/>, pass <see cref="AsSpan"/> on, and give it back. Only a type that is new
/// gets an array of its own.</para>
/// <para>Whoever borrowed a set is the only one who writes to it. Functions called in the meantime, the same one
/// included, borrow another set, so nothing they do moves or overwrites these types. A span is good until the next
/// <see cref="add(Type)"/> of its owner (the list may have grown into another array then) or the release. Debug builds
/// throw the array of a released set away and fill it with null, so a span that is used too long finds null there. They
/// also check that a set goes back once, to the checker it came from, and on the thread that borrowed it.</para>
/// <para>If an exception passes, the sets that were borrowed at that time are not given back. That is safe: they are in
/// nobody's list, so the garbage collector takes them, and the next one who borrows gets another or a new set.</para>
/// <para>Go has a slice, and a map for the duplicates if the set is large. The map is a hash table of type ids here, and
/// only sets that are asked for duplicates have one.</para>
/// </remarks>
internal sealed class temporaryTypeSet
{
    private const int initialCapacity = 16;
    internal const int maxRetainedCapacity = 4096;

    // Up to this size a search through the list is faster than hashing. Go: orderedSetMapThreshold.
    private const int linearMax = 16;

    // Always exactly a Type[]: that makes the stores and spans below safe without the runtime's check of the array type.
    private Type[] items = new Type[initialCapacity];
    private int count;

    // Open addressing, 0 is a free slot, and at most half of them are used. It has the first idCount of the items.
    private uint[] ids = [];
    private int idCount;

    internal temporaryTypeSet next;

#if DEBUG
    internal Checker borrowedFrom;
    internal int borrowedOnThread;
#endif

    internal int Count => count;

    internal int Capacity => items.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ReadOnlySpan<Type> AsSpan() => writable();

    // SAFETY: 0 <= count <= items.Length, and items is exactly a Type[] (see above).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<Type> writable() => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetArrayDataReference(items), count);

    internal Type this[int index]
    {
        get => AsSpan()[index];
        set
        {
            forgetIds();
            writable()[index] = value;
        }
    }

    // Go: append(set.values, value), and orderedSet.add
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void add(Type value)
    {
        if (count == items.Length)
        {
            grow(count + 1);
        }
        count++;
        writable()[count - 1] = value;
    }

    internal void add(ReadOnlySpan<Type> values)
    {
        if (items.Length - count < values.Length)
        {
            grow(count + values.Length);
        }
        count += values.Length;
        values.CopyTo(writable()[(count - values.Length)..]);
    }

    // Go: slices.Insert(set.values, index, value)
    internal void insert(int index, Type value)
    {
        add(value);
        var span = writable();
        span[index..^1].CopyTo(span[(index + 1)..]);
        span[index] = value;
        forgetIds();
    }

    // Go: slices.Delete(set.values, index, index + n)
    internal void delete(int index, int n = 1)
    {
        var span = writable();
        span[(index + n)..].CopyTo(span[index..]);
        count -= n;
        forgetIds();
    }

    internal void truncate(int length)
    {
        Debug.Assert(length <= count);
        count = length;
        forgetIds();
    }

    internal bool contains(Type value)
    {
        if (count > linearMax)
        {
            return containsId(value.id);
        }
        foreach (var t in AsSpan())
        {
            if (t == value)
            {
                return true;
            }
        }
        return false;
    }

    private bool containsId(uint id)
    {
        if (ids.Length < count * 2)
        {
            ids = new uint[BitOperations.RoundUpToPowerOf2((uint)count * 4)];
            idCount = 0;
        }
        for (; idCount < count; idCount++)
        {
            slotOf(items[idCount].id) = items[idCount].id;
        }
        return slotOf(id) != 0;
    }

    /// <summary>The slot with this id, or the free one where it belongs.</summary>
    private ref uint slotOf(uint id)
    {
        var mask = ids.Length - 1;
        for (var i = (int)(id * 0x9e3779b9u >> 7); ; i++)
        {
            ref var slot = ref ids[i & mask];
            if (slot == id || slot == 0)
            {
                return ref slot;
            }
        }
    }

    private void forgetIds()
    {
        if (idCount != 0)
        {
            Array.Clear(ids);
            idCount = 0;
        }
    }

    // replace preserves order. The caller must ensure newValue is not already in the set.
    internal bool replace(Type oldValue, Type newValue)
    {
        var span = writable();
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == oldValue)
            {
                span[i] = newValue;
                forgetIds();
                return true;
            }
        }
        return false;
    }

    /// <summary>Sorts the types and removes duplicates.</summary>
    internal void sortAndDeduplicate()
    {
        if (count < 2)
        {
            return;
        }
        var span = writable();
        CheckerUtil.sortTypes(span);
        var unique = 1;
        for (var i = 1; i < span.Length; i++)
        {
            var t = span[i];
            if (t != span[unique - 1])
            {
                span[unique] = t;
                unique++;
            }
        }
        truncate(unique);
    }

    /// <summary>Makes the set ready to be borrowed again. The types stay in the array, they live as long as the checker.</summary>
    internal void reset()
    {
#if DEBUG
        // A span kept after the release reads null, and never what the next borrower writes. The new array is only as large
        // as what was used: one as large as the old would cost a set that grew large once its full size at every release,
        // and made the stress tests of the scoreboard (relationComplexitySharedCheckOrder and others) 2.5 times slower than
        // in main's debug build.
        Array.Clear(items);
        items = new Type[Math.Max(initialCapacity, count)];
#endif
        count = 0;
        forgetIds();
        if (items.Length > maxRetainedCapacity)
        {
            // Do not retain arbitrarily large temporary unions and their dedup maps.
            items = new Type[initialCapacity];
            ids = [];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void grow(int capacity)
    {
        var grown = new Type[Math.Max(capacity, items.Length * 2)];
        AsSpan().CopyTo(grown);
        items = grown;
    }
}

public sealed partial class Checker
{
    internal temporaryTypeSet getTemporaryTypeSet()
    {
        var set = freeTypeSets;
        if (set == null)
        {
            set = new temporaryTypeSet();
        }
        else
        {
            freeTypeSets = set.next;
            set.next = null;
        }
#if DEBUG
        set.borrowedFrom = this;
        set.borrowedOnThread = Environment.CurrentManagedThreadId;
#endif
        return set;
    }

    internal void releaseTemporaryTypeSet(temporaryTypeSet set)
    {
#if DEBUG
        Debug.Assert(set.borrowedFrom == this, "A set that is not borrowed, or borrowed from another checker");
        Debug.Assert(set.borrowedOnThread == Environment.CurrentManagedThreadId);
        set.borrowedFrom = null;
#endif
        set.reset();
        set.next = freeTypeSets;
        freeTypeSets = set;
    }
}
