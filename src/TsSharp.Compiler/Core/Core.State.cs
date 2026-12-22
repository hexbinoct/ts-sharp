// C#-only performance overloads (no Go counterpart) of the slice helpers in tsc/internal/core/core.go.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Core;

/// <summary>
/// Allocation-free variants of the <c>core</c> slice helpers. Go closures that capture locals stay on the stack (escape
/// analysis); a capturing C# lambda allocates a closure and a delegate on every call. These overloads take the
/// captured values as an explicit <paramref name="state"/> argument so the callback can be a <c>static</c> lambda,
/// whose delegate is cached: <c>CoreUtil.FindLastIndex(list, mapper, static (mapper, m) => m == mapper)</c>. They
/// behave exactly like the overloads without state (same order of callback invocations, same results).
/// </summary>
public static partial class CoreUtil
{
    public static T[]? Filter<T, TState>(T[]? slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            if (!f(state, slice[i]))
            {
                // Find the next kept element so the result can be sized to an upper bound up front.
                int j = i + 1;
                while (j < slice.Length && !f(state, slice[j]))
                {
                    j++;
                }
                var result = new List<T>(i + slice.Length - j);
                result.AddRange(new ReadOnlySpan<T>(slice, 0, i));
                if (j < slice.Length)
                {
                    result.Add(slice[j]);
                    for (j++; j < slice.Length; j++)
                    {
                        T value = slice[j];
                        if (f(state, value))
                        {
                            result.Add(value);
                        }
                    }
                }
                return result.ToArray();
            }
        }
        return slice;
    }

    public static U[]? Map<T, U, TState>(T[]? slice, TState state, Func<TState, T, U> f)
        where TState : allows ref struct
    {
        if (slice is null)
        {
            return null;
        }
        var result = new U[slice.Length];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Length; i++)
        {
            dst[i] = f(state, slice[i]);
        }
        return result;
    }

    public static U[]? MapIndex<T, U, TState>(T[]? slice, TState state, Func<TState, T, int, U> f)
        where TState : allows ref struct
    {
        if (slice is null)
        {
            return null;
        }
        var result = new U[slice.Length];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Length; i++)
        {
            dst[i] = f(state, slice[i], i);
        }
        return result;
    }

    public static T[]? SameMap<T, TState>(T[]? slice, TState state, Func<TState, T, T> f)
        where TState : allows ref struct
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            var value = slice[i];
            var mapped = f(state, value);
            if (!EqualityComparer<T>.Default.Equals(mapped, value))
            {
                var result = new T[slice.Length];
                Array.Copy(slice, result, i);
                result[i] = mapped;
                for (int j = i + 1; j < slice.Length; j++)
                {
                    result[j] = f(state, slice[j]);
                }
                return result;
            }
        }
        return slice;
    }

    public static bool Some<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        foreach (var value in slice)
        {
            if (f(state, value))
            {
                return true;
            }
        }
        return false;
    }

    public static bool Some<T, TState>(List<T>? slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct => Some(AsSpan(slice), state, f);

    public static bool Every<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        foreach (var value in slice)
        {
            if (!f(state, value))
            {
                return false;
            }
        }
        return true;
    }

    public static bool Every<T, TState>(List<T>? slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct => Every(AsSpan(slice), state, f);

    public static T? Find<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        foreach (var value in slice)
        {
            if (f(state, value))
            {
                return value;
            }
        }
        return default;
    }

    public static int FindIndex<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        for (int i = 0; i < slice.Length; i++)
        {
            if (f(state, slice[i]))
            {
                return i;
            }
        }
        return -1;
    }

    public static int FindLastIndex<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        for (int i = slice.Length - 1; i >= 0; i--)
        {
            if (f(state, slice[i]))
            {
                return i;
            }
        }
        return -1;
    }

    public static int FindLastIndex<T, TState>(List<T>? slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct => FindLastIndex(AsSpan(slice), state, f);

    public static int CountWhere<T, TState>(ReadOnlySpan<T> slice, TState state, Func<TState, T, bool> f)
        where TState : allows ref struct
    {
        int count = 0;
        foreach (var value in slice)
        {
            if (f(state, value))
            {
                count++;
            }
        }
        return count;
    }
}
