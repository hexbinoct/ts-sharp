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
        new("interior.end-of-small-array", run => EndOfArray(run, [1, 2, 3, 4, 7, 8, 30, 31, 100, 500, 1000])),
        new("interior.end-of-medium-array", run => EndOfArray(run, [4000, 5000, 8000, 8001, 20_000, 21_000])),
        new("interior.end-of-large-array", run => EndOfArray(run, [21_300, 30_000, 100_000, 262_144, 300_000, 1_500_000])),
        new("interior.empty-end", EmptyEnds),
        new("interior.not-in-heap", NotInHeap),
        new("interior.ref-fields", RefFields),
        new("interior.frames", Frames),
        new("interior.released", Released),
        new("interior.beginning", Beginning, Alone: true),
    ];

    private sealed class Three(long first)
    {
        public long First = first, Second = 2, Third = 3;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe nint Address(object o) => *(nint*)Unsafe.AsPointer(ref o);

    /// <summary>
    /// An object that begins a block of ts-sharp's collector, and the one that ends right there. (Looked for by address; with another collector, any two
    /// that are 32 bytes apart.)
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Three? Kept, WeakReference? Before) NeighboursAtABlock()
    {
        var last = new Three(0);
        for (int i = 1; i < 3_000_000; i++)
        {
            var next = new Three(i);
            if (Address(next) - Address(last) == 32 && (Address(next) & 0x7FFF) == 0)
            {
                return (next, new WeakReference(last));
            }
            last = next;
        }
        return default;
    }

    /// <summary>
    /// Compiled code holds references to the very beginning of an object, for as long as a thread waits: the base of its static fields. That must keep this object
    /// alive. But where objects have no headers, it is also the end of the object before, which should not live as long as the thread.
    /// </summary>
    private static void Beginning(Run run)
    {
        for (int round = 0; round < 10; round++)
        {
            (Three? kept, WeakReference? before) = NeighboursAtABlock();
            if (kept == null)
            {
                continue;
            }
            long first = kept.First;
            ref long beginning = ref Unsafe.Subtract(ref kept.First, 1);
            kept = null;
            GC.Collect();
            Check.That(!before!.IsAlive, "an object is kept alive by a reference to the beginning of the next one");
            Check.Equal(first, Unsafe.Add(ref beginning, 1), "the first field of an object, reached from its beginning");
        }
    }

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

    private const int Neighbour = 0x1234567;

    /// <summary>The end of an array that nothing else refers to, and an object that was allocated right behind it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int NewEnd(int length, int seed, bool span, out int[] next)
    {
        var array = new int[length];
        next = new int[length < 21_250 ? 4 : length]; // large objects lie next to large ones
        next.AsSpan().Fill(Neighbour);
        for (int i = 0; i < length; i++)
        {
            array[i] = seed + i;
        }
        if (span)
        {
            return ref MemoryMarshal.GetReference(array.AsSpan(length));
        }
        return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), length);
    }

    /// <summary>
    /// A ref to the end of an array, behind its last element, keeps the array alive, too, even if it is the only one: loops that
    /// go backwards start there. The address is also that of the header of the next object, if that follows directly.
    /// </summary>
    private static void EndOfArray(Run run, int[] lengths)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(20) * lengths.Length; i > 0; i--)
            {
                int length = lengths[i % lengths.Length], seed = rng.Next(1 << 20);
                bool span = rng.OneIn(2);
                ref int end = ref NewEnd(length, seed, span, out var next);
                bool together = Heap.Address(next) - Heap.HeaderSize == EndAddress(ref end);
                GC.Collect(rng.OneIn(3) ? 0 : GC.MaxGeneration);
                // Takes the memory if the array was freed.
                for (int j = 0; j < (length > 50_000 ? 2 : 50); j++)
                {
                    Heap.Opaque(new int[length]).AsSpan().Fill(-1);
                }
                Heap.Garbage(rng, 300);
                for (int j = 1; j <= length; j++)
                {
                    int value = Unsafe.Subtract(ref end, j);
                    if (value != seed + length - j)
                    {
                        Check.Fail($"element {length - j} of {length}, read backwards from {(span ? "an empty span at" : "a ref to")} the end of the array, which nothing else keeps alive, is {value} instead of {seed + length - j} (the next object follows {(together ? "directly" : "elsewhere")})");
                    }
                }
                Check.That(next.Length == (length < 21_250 ? 4 : length) && !next.AsSpan().ContainsAnyExcept(Neighbour), "the object behind an array changed");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe nint EndAddress(ref int end) => (nint)Unsafe.AsPointer(ref end);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Span<byte> EmptyEnd(int length) => new byte[length].AsSpan(length);

    /// <summary>Many empty spans at the ends of arrays: the last ones point out of the memory that is in use.</summary>
    private static void EmptyEnds(Run run)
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
