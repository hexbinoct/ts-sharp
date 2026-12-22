// Ported from TypeScript v7.1.2: tsc/internal/core/arena_test.go
// The C# Arena is a plain allocator (no chunks; see Core/Arena.cs), so TestArenaBoundsSingleValueRetention, which
// checks that a live value does not pin a Go chunk, has no counterpart. The other two tests use a struct element type,
// which keeps Go's value semantics for slices (NewSlice / NewSlice1 / Clone return arrays of values).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.CoreTests;

public class ArenaTests
{
    private record struct Value(int Number, string? Text);

    [Fact]
    public void TestArenaMixedSingleValuesAndSlices()
    {
        var arena = new Arena<Value>();
        Assert.Null(arena.NewSlice(0));
        Value first = arena.New();
        first = first with { Number = 1, Text = "first" };
        Value[] small = arena.NewSlice1(new Value(3, "small"));
        Value[]? copyOfSmall = arena.Clone(small);
        small[0].Number = 4;
        var slices = new List<Value[]>(7);
        foreach (int size in new[] { 1, 2, 31, 32, 33, 64, 100 })
        {
            Value[] slice = arena.NewSlice(size)!;
            Assert.Equal(size, slice.Length);
            for (int i = 0; i < slice.Length; i++)
            {
                Assert.Equal(default, slice[i]);
                slice[i] = new Value(i + size, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            slices.Add(slice);
            Assert.Equal(default, arena.New());
        }
        Value[] values = arena.NewSlice(100)!;
        Assert.Equal(100, values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            values[i].Number = i;
        }
        Value last = arena.New() with { Number = 2, Text = "last" };
        for (int i = 0; i < 1024; i++)
        {
            arena.New();
        }
        arena = new Arena<Value>();
        System.GC.Collect();
        Assert.Equal(1, first.Number);
        Assert.Equal("first", first.Text);
        Assert.Equal(2, last.Number);
        Assert.Equal("last", last.Text);
        Assert.Equal(4, small[0].Number);
        Assert.Equal("small", small[0].Text);
        Assert.Equal(3, copyOfSmall![0].Number);
        Assert.Equal("small", copyOfSmall[0].Text);
        foreach (Value[] slice in slices)
        {
            for (int i = 0; i < slice.Length; i++)
            {
                Assert.Equal(i + slice.Length, slice[i].Number);
                Assert.Equal(slice.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), slice[i].Text);
            }
        }
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(i, values[i].Number);
        }
        _ = arena;
    }

    private sealed class Empty;

    [Fact]
    public void TestArenaZeroSizedValues()
    {
        var arena = new Arena<Empty>();
        for (int i = 0; i < 1024; i++)
        {
            Assert.NotNull(arena.New());
        }
        Empty[]? values = arena.NewSlice(300);
        Assert.Equal(300, values!.Length);
    }
}
