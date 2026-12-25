using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.GcStress;

/// <summary>References into the middle of objects, often the only ones that keep the object alive.</summary>
internal static class InteriorTests
{
    public static readonly Test[] All =
    [
        new("interior.array-elements", ArrayElements),
        new("interior.large-arrays", LargeArrays),
        new("interior.fields", Fields),
        new("interior.strings", Strings),
        new("interior.boxes", Boxes),
        new("interior.end-of-array", EndOfArray),
        new("interior.not-in-heap", NotInHeap),
        new("interior.ref-fields", RefFields),
        new("interior.frames", Frames),
        new("interior.released", Released),
    ];

    private static void Collect(Rng rng)
    {
        Heap.Garbage(rng, 100);
        if (rng.OneIn(2)) GC.Collect(); else Heap.Some(rng);
        Heap.Garbage(rng, 300);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int NewArrayElement(int length, int index, int seed)
    {
        var array = new int[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = seed + i;
        }
        return ref array[index];
    }

    private static void ArrayElements(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(150); i > 0; i--)
            {
                int length = rng.Between(1, rng.OneIn(3) ? 5000 : 40), index = rng.Next(length), seed = rng.Next(1 << 20);
                ref int element = ref NewArrayElement(length, index, seed);
                Collect(rng);
                Check.Equal(seed + index, element, $"element {index} of {length}, which only a ref keeps alive");
                Check.Equal(seed, Unsafe.Subtract(ref element, index), "the first element, reached from a ref to another");
                Check.Equal(seed + length - 1, Unsafe.Add(ref element, length - 1 - index), "the last element, reached from a ref to another");
            }
        });
    }

    private static void LargeArrays(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(25); i > 0; i--)
            {
                int length = MemoryTests.Edges[rng.Next(MemoryTests.Edges.Length)] / 4 + 1, index = rng.OneIn(4) ? length - 1 : rng.Next(length), seed = rng.Next(1 << 20);
                ref int element = ref NewArrayElement(length, index, seed);
                Collect(rng);
                var other = new int[length]; // takes the memory if the array was freed
                other.AsSpan().Fill(-1);
                Check.Equal(seed + index, element, $"element {index} of {length}, which only a ref keeps alive");
                var all = MemoryMarshal.CreateSpan(ref Unsafe.Subtract(ref element, index), length);
                for (int j = 0; j < length; j += 97)
                {
                    Check.Equal(seed + j, all[j], $"element {j} of {length}, reached from a ref to another");
                }
                GC.KeepAlive(other);
            }
        });
    }

    private struct Inner
    {
        public object? Object;
        public long Number;
    }

    private class Holder
    {
        public string? Text;
        public Inner Inner;
        public Inner[]? Array;
        public long Last;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref long NewField(int kind, int seed)
    {
        var holder = new Holder { Text = seed.ToString(), Inner = new Inner { Object = new int[] { seed }, Number = seed }, Last = seed };
        switch (kind)
        {
            case 0: return ref holder.Inner.Number;
            case 1: return ref holder.Last;
            case 2:
                var array = new Inner[10];
                array[7] = holder.Inner;
                return ref array[7].Number;
            default:
                var grid = new Inner[3, 5];
                grid[2, 3] = holder.Inner;
                return ref grid[2, 3].Number;
        }
    }

    private static void Fields(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(150); i > 0; i--)
            {
                int kind = rng.Next(4), seed = rng.Next(1 << 30);
                ref long number = ref NewField(kind, seed);
                Collect(rng);
                Check.Equal(seed, number, "a field that only a ref keeps alive");
                if (kind != 1)
                {
                    // The object around it must have been marked with all it refers to.
                    Inner sample = default;
                    nint distance = Unsafe.ByteOffset(ref Unsafe.As<long, byte>(ref sample.Number), ref Unsafe.As<object?, byte>(ref sample.Object));
                    object? neighbour = Unsafe.As<long, object?>(ref Unsafe.AddByteOffset(ref number, distance));
                    Check.That(neighbour is int[] array && array[0] == seed, "what the object around a ref refers to changed");
                }
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ReadOnlySpan<char> NewText(int length, int start) => string.Create(length, 0, (span, _) =>
    {
        for (int i = 0; i < span.Length; i++)
        {
            span[i] = (char)('a' + i % 26);
        }
    }).AsSpan(start);

    private static void Strings(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            Span<byte> space = stackalloc byte[500];
            for (int i = run.Scale(150); i > 0; i--)
            {
                int length = rng.OneIn(10) ? rng.Between(40_000, 200_000) : rng.Between(1, 300), start = rng.Next(length);
                var text = NewText(length, start);
                var onStack = space[..rng.Next(500)];
                onStack.Fill(7);
                Collect(rng);
                Check.Equal(length - start, text.Length, "the length of a span");
                for (int j = 0; j < text.Length; j++)
                {
                    if (text[j] != (char)('a' + (start + j) % 26))
                    {
                        Check.Fail($"character {j} of a span from {start} of a string of {length}, which only the span keeps alive, changed");
                    }
                }
                Check.That(!onStack.ContainsAnyExcept((byte)7), "memory on the stack changed");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref Inner NewBox(int seed)
    {
        object box = new Inner { Object = new int[] { seed }, Number = seed };
        return ref Unsafe.Unbox<Inner>(box);
    }

    private static void Boxes(Run run)
    {
        for (int i = run.Scale(150); i > 0; i--)
        {
            int seed = run.Rng.Next(1 << 30);
            ref var inner = ref NewBox(seed);
            Collect(run.Rng);
            Check.That(inner.Number == seed && ((int[])inner.Object!)[0] == seed, "a boxed value that only a ref keeps alive changed");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Span<byte> EmptyEnd(int length) => new byte[length].AsSpan(length);

    /// <summary>
    /// A span of length 0 at the end of an array points behind it: to the next object, to free memory, or out of the heap.
    /// Nobody may read there, but the collector finds the pointer on the stack.
    /// </summary>
    private static void EndOfArray(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(150); i > 0; i--)
            {
                var a = EmptyEnd(rng.Next(64) * 8);
                var b = EmptyEnd(MemoryTests.Edges[rng.Next(40)]);
                var c = EmptyEnd(rng.Next(3000));
                var d = Array.Empty<byte>().AsSpan();
                Collect(rng);
                Check.That(a.IsEmpty && b.IsEmpty && c.IsEmpty && d.IsEmpty, "an empty span changed");
            }
        });
    }

    private static int s_number;
    private static readonly int[] s_table = [11, 22, 33];

    /// <summary>Pointers of the kinds a collector meets in roots and must leave alone.</summary>
    private static unsafe void NotInHeap(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(80); i > 0; i--)
            {
                int local = i;
                byte* native = (byte*)NativeMemory.Alloc(1000);
                new Span<byte>(native, 1000).Fill(9);
                ref int toStack = ref local;
                ref int toStatic = ref s_number;
                ref byte toNative = ref native[500];
                ref byte toNull = ref Unsafe.NullRef<byte>();
                ref byte toNearNull = ref Unsafe.AsRef<byte>((void*)16);
                ref int toFrozen = ref s_table[1];
                ReadOnlySpan<byte> toData = "in the read-only data of the program"u8;
                ref readonly char toLiteral = ref "a literal".AsSpan()[2];
                Span<object?> objects = new object?[3];
                objects[1] = new int[] { i };
                Collect(rng);
                Check.That(toStack == i && toNative == 9 && toFrozen == 22 && toData[7] == 'r' && toLiteral == 'l' && ((int[])objects[1]!)[0] == i, "a reference to something outside of the heap changed");
                Check.That(Unsafe.IsNullRef(ref toNull) && Unsafe.AreSame(ref toNearNull, ref Unsafe.AsRef<byte>((void*)16)), "a null reference changed");
                Volatile(ref toStatic);
                NativeMemory.Free(native);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Volatile(ref int number) => System.Threading.Interlocked.Increment(ref number);

    private ref struct Cursor
    {
        public ref long Position;
        public Span<Inner> Items;
        public ReadOnlySpan<char> Text;
        public object Object;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Cursor NewCursor(int seed)
    {
        var numbers = new long[50];
        numbers[20] = seed;
        var items = new Inner[40];
        items[33] = new Inner { Number = seed, Object = seed.ToString() };
        return new Cursor { Position = ref numbers[20], Items = items.AsSpan(30, 5), Text = (seed + " text").AsSpan(1), Object = new[] { seed } };
    }

    private static void Verify(in Cursor cursor, int seed)
    {
        Check.That(cursor.Position == seed && cursor.Items[3].Number == seed && (string)cursor.Items[3].Object! == seed.ToString()
            && cursor.Text.SequenceEqual((seed + " text").AsSpan(1)) && ((int[])cursor.Object)[0] == seed, "a ref struct changed");
    }

    private static void RefFields(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(100); i > 0; i--)
            {
                int seed = rng.Next(1 << 30);
                var cursor = NewCursor(seed);
                var second = NewCursor(seed + 1);
                Collect(rng);
                Verify(cursor, seed);
                var other = cursor;
                cursor = second;
                second = other;
                Collect(rng);
                Verify(second, seed);
                Verify(cursor, seed + 1);
            }
        });
    }

    /// <summary>Refs, spans and objects in many frames of one stack.</summary>
    private static void Frames(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(5); i > 0; i--)
            {
                Descend(rng, rng.Between(20, 1500));
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Descend(Rng rng, int depth)
    {
        if (depth == 0)
        {
            Heap.Full();
            return 0;
        }
        int length = rng.Between(1, 60), index = rng.Next(length);
        ref int element = ref NewArrayElement(length, index, depth);
        var text = NewText(30, depth % 30);
        object plain = depth % 2 == 0 ? new int[] { depth } : depth;
        Span<int> onStack = stackalloc int[rng.Next(20)];
        onStack.Fill(depth);
        if (rng.OneIn(200))
        {
            Heap.Some(rng);
        }
        int below = Descend(rng, depth - 1);
        if (element != depth + index || text[0] != 'a' + depth % 30 % 26 || (plain is int[] array ? array[0] : (int)plain) != depth || onStack.ContainsAnyExcept(depth))
        {
            Check.Fail($"a local variable changed, {depth} frames above a collection");
        }
        return below + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int NewWatched(List<WeakReference> watched)
    {
        var array = new int[100];
        array[60] = 60;
        watched.Add(new WeakReference(array));
        return ref array[60];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Use(ref int number) => Check.Equal(60, number, "an element that a ref keeps alive");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HoldAndRelease(Run run, List<WeakReference> watched)
    {
        ref int element = ref NewWatched(watched);
        Collect(run.Rng);
        GC.Collect();
        Check.That(watched[^1].IsAlive, "a weak reference to an array was cleared, though there is a ref to one of its elements");
        Use(ref element);
    }

    /// <summary>A ref keeps the object alive for as long as it is needed, and not longer.</summary>
    private static void Released(Run run)
    {
        var watched = new List<WeakReference>();
        for (int i = 0; i < run.Scale(20); i++)
        {
            HoldAndRelease(run, watched);
        }
        Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "arrays stay alive after the last ref to an element is gone");
    }
}
