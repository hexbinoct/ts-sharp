// Ported from TypeScript v7.1.2: tsc/internal/core/arena.go (API only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.Core;

/// <summary>
/// Go: <c>core.Arena[T]</c>. Go allocates values and slices out of chunks to keep them together; the .NET GC's bump
/// allocator already gives that locality, so each call is a plain allocation (PERF: same results, no chunking). For a
/// Go <c>Arena[S]</c> of struct S, T is the C# class that S maps to; <c>New()</c> returns a fresh zero value, like Go's
/// <c>*S</c>. A Go <c>Arena[[]X]</c> (New() returns <c>*[]X</c>) is an <c>Arena&lt;StrongBox&lt;X[]&gt;&gt;</c>.
/// </summary>
public sealed class Arena<T> where T : new()
{
    /// <summary>Allocate a single zero-valued element.</summary>
    public T New() => new();

    /// <summary>Allocate an array of the given size (Go returns nil for size 0).</summary>
    public T[]? NewSlice(int size) => size == 0 ? null : new T[size];

    public T[] NewSlice1(T t) => [t];

    /// <summary>Copy of <paramref name="t"/>, or nil when it is empty.</summary>
    public T[]? Clone(System.ReadOnlySpan<T> t) => t.Length == 0 ? null : t.ToArray();
}
