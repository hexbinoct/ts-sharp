using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>What the allocator returns: zeroed, aligned, not overlapping, and used again after an object has died.</summary>
internal static class MemoryTests
{
    public static readonly Test[] All =
    [
        new("memory.zeroed", Zeroed),
        new("memory.zeroed-small", ZeroedSmall),
        new("memory.sizes", Sizes),
        new("memory.gaps", Gaps),
        new("memory.large", Large),
        new("memory.large-references", LargeReferences),
        new("memory.uninitialized", Uninitialized),
        new("memory.reuse-small", run => Reuse(run, run.Scale(1500), 2000, 100), Alone: true),
        new("memory.reuse-medium", run => Reuse(run, run.Scale(1500), 1, 60_000), Alone: true),
        new("memory.reuse-large", run => Reuse(run, run.Scale(3000), 1, 1_000_000), Alone: true),
        new("memory.reuse-holes", ReuseHoles, Alone: true),
        new("memory.reuse-medium-gaps", ReuseMediumGaps, Alone: true),
        new("memory.reuse-pinned", ReusePinned, Alone: true),
        new("memory.end-of-project", EndOfProject, Quiet: true),
        new("memory.exhausted", Exhausted, Alone: true),
        new("memory.locked-pages", LockedPages),
        new("memory.strings", Strings),
        new("memory.boxes", Boxes),
        new("memory.too-large", TooLarge, Alone: true),
    ];

    /// <summary>Lengths on both sides of every size at which a collector may change its mind.</summary>
    internal static readonly int[] Edges =
    [
        .. new[] { 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536, 85_000, 98304, 131072, 262144, 524288, 1 << 20, 2 << 20, 4 << 20, 5_000_000 }
            .SelectMany(size => new[] { size - 33, size - 32, size - 25, size - 24, size - 23, size - 17, size - 16, size - 15, size - 8, size - 7, size - 1, size, size + 1, size + 8 })
    ];

    private struct Triple
    {
        public byte A, B, C;
    }

    private struct WithReference
    {
        public long Number;
        public object? Reference;
        public int Other;
    }

    private sealed class Fields
    {
        public long A;
        public object? B;
        public int C;
        public string? D;
        public WithReference E;
    }

    private static unsafe void CheckZero(Array array, int bytes)
    {
        ref byte data = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(array);
        fixed (byte* start = &data)
        {
            Check.That((nint)start % 8 == 0, $"a new array is not aligned: {(nint)start:x}");
            int at = new ReadOnlySpan<byte>(start, bytes).IndexOfAnyExcept((byte)0);
            Check.That(at < 0, $"byte {at} of {bytes} of a new {array.GetType().Name} is not zero");
        }
        CheckHeader(array);
    }

    private static void CheckHeader(object o)
    {
        uint header = Heap.Header(o);
        if (header != 0)
        {
            Check.Fail($"the header of a new {o.GetType().Name} is {header:x} instead of 0");
        }
    }

    private static void Zeroed(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(1500); i > 0; i--)
            {
                int size = rng.Next(20) switch
                {
                    0 => Edges[rng.Next(Edges.Length)],
                    1 => rng.Next(300_000),
                    _ => rng.Next(4000),
                };
                switch (rng.Next(6))
                {
                    case 0: var bytes = new byte[size]; CheckZero(bytes, size); bytes.AsSpan().Fill(0xEE); break;
                    case 1: var longs = new long[size / 8]; CheckZero(longs, size / 8 * 8); longs.AsSpan().Fill(-1); break;
                    case 2: var objects = new object?[size / 8]; CheckZero(objects, size / 8 * 8); objects.AsSpan().Fill("not null"); break;
                    case 3: var triples = new Triple[size / 3]; CheckZero(triples, size / 3 * 3); triples.AsSpan().Fill(new Triple { A = 1, B = 2, C = 3 }); break;
                    case 4:
                        var structs = new WithReference[size / 24];
                        CheckZero(structs, size / 24 * 24);
                        structs.AsSpan().Fill(new WithReference { Number = -1, Reference = structs, Other = -1 });
                        break;
                    default: var pinned = GC.AllocateArray<byte>(size, pinned: true); CheckZero(pinned, size); pinned.AsSpan().Fill(0xEE); break;
                }
                if (rng.OneIn(3))
                {
                    Heap.Garbage(rng, 50);
                }
                if (rng.OneIn(100))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    /// <summary>Objects made by the short path of the allocator, many of them, in memory that was in use before.</summary>
    private static void ZeroedSmall(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var keep = new object?[1000];
            for (int round = run.Scale(60); round > 0; round--)
            {
                for (int i = 0; i < 4000; i++)
                {
                    var o = new Fields();
                    if (o.A != 0 || o.B != null || o.C != 0 || o.D != null || o.E.Number != 0 || o.E.Reference != null || o.E.Other != 0)
                    {
                        Check.Fail("a new object is not zeroed");
                    }
                    CheckHeader(o);
                    (o.A, o.B, o.C, o.D, o.E) = (-1, o, -1, "x", new WithReference { Number = -1, Reference = o, Other = -1 });
                    var small = new int[rng.Next(12)];
                    if (small.AsSpan().ContainsAnyExcept(0))
                    {
                        Check.Fail($"a new array of {small.Length} numbers is not zeroed");
                    }
                    CheckHeader(small);
                    small.AsSpan().Fill(-1);
                    if (rng.OneIn(5))
                    {
                        keep[rng.Next(keep.Length)] = rng.OneIn(2) ? o : small; // leaves holes behind
                    }
                    if (rng.OneIn(7))
                    {
                        RuntimeHelpers.GetHashCode(o); // writes to the header
                    }
                }
                if (rng.OneIn(4))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    /// <summary>Neighbours of all sizes: writing to one to its last byte must not change another.</summary>
    private static void Sizes(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var arrays = new byte[2000][];
            static byte Value(int index) => (byte)(index * 7 + 1);
            void Verify(int i)
            {
                if (arrays[i].AsSpan().ContainsAnyExcept(Value(i)))
                {
                    Check.Fail($"array {i}, with {arrays[i].Length} bytes, was overwritten");
                }
            }
            void Replace(int i, int length)
            {
                arrays[i] = new byte[length];
                arrays[i].AsSpan().Fill(Value(i));
            }
            for (int i = 0; i < arrays.Length; i++)
            {
                Replace(i, i);
            }
            for (int round = run.Scale(8); round > 0; round--)
            {
                for (int i = 0; i < arrays.Length; i++)
                {
                    Verify(i);
                    if (rng.OneIn(3))
                    {
                        Replace(i, rng.OneIn(200) ? Edges[rng.Next(Edges.Length)] : rng.Next(3000));
                    }
                }
                Heap.Some(rng);
            }
            for (int i = 0; i < arrays.Length; i++)
            {
                Verify(i);
            }
        });
    }

    private sealed class Block(int number, int length)
    {
        public readonly int Number = number;
        public readonly Block?[] Others = new Block?[1 + number % 3];
        public readonly int[] Data = Numbers(number, length);

        private static int[] Numbers(int number, int length)
        {
            var data = new int[length];
            data.AsSpan().Fill(number);
            return data;
        }

        public bool Intact => !Data.AsSpan().ContainsAnyExcept(Number);
    }

    /// <summary>
    /// Many collections in a row, each of which leaves gaps of other sizes between objects that stay. New objects go into the
    /// gaps, up to the last byte, and everything is compared each time.
    /// </summary>
    private static void Gaps(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var blocks = new Block[6000];
            int next = 1;
            Block New()
            {
                int length = rng.Next(12) switch { 0 => rng.Next(2000), 1 or 2 => rng.Next(200), 3 or 4 => 0, _ => rng.Next(24) };
                var block = new Block(next++, length);
                for (int i = 0; i < block.Others.Length; i++)
                {
                    block.Others[i] = blocks[rng.Next(blocks.Length)];
                    if (block.Others[i] is { } other)
                    {
                        Array.Clear(other.Others); // no long chains
                    }
                }
                return block;
            }
            for (int i = 0; i < blocks.Length; i++)
            {
                blocks[i] = New();
            }
            for (int round = run.Scale(60); round > 0; round--)
            {
                // Sometimes nearly all die, sometimes few; sometimes neighbours, sometimes here and there.
                int one = rng.Between(2, 30), length = rng.OneIn(3) ? rng.Between(2, 40) : 1;
                for (int i = 0; i < blocks.Length; i++)
                {
                    if (rng.OneIn(one * length))
                    {
                        for (int j = i; j < Math.Min(i + length, blocks.Length); j++)
                        {
                            blocks[j] = New();
                        }
                    }
                }
                if (rng.OneIn(3)) GC.Collect(); else GC.Collect(rng.Next(3), GCCollectionMode.Forced, blocking: true);
                foreach (var block in blocks)
                {
                    if (!block.Intact)
                    {
                        Check.Fail($"object {block.Number} with {block.Data.Length} numbers changed");
                    }
                    foreach (var other in block.Others)
                    {
                        if (other is { Intact: false })
                        {
                            Check.Fail($"object {other.Number}, to which object {block.Number} refers, changed");
                        }
                    }
                }
            }
        });
    }

    private static void Large(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var live = new List<(long[] Data, long Key)>();
            static bool Intact(long[] data, long key)
            {
                for (int i = 0; i < data.Length; i += 61)
                {
                    if (data[i] != key + i)
                    {
                        return false;
                    }
                }
                return data.Length == 0 || data[^1] == key + data.Length - 1;
            }
            for (int i = run.Scale(250); i > 0; i--)
            {
                int bytes = rng.OneIn(3) ? Edges[rng.Next(Edges.Length)] : rng.Between(60_000, rng.OneIn(10) ? 9_000_000 : 1_200_000);
                var data = new long[bytes / 8];
                Check.That(!data.AsSpan().ContainsAnyExcept(0), $"a new array of {bytes} bytes is not zeroed");
                long key = (long)rng.Next();
                for (int j = 0; j < data.Length; j++)
                {
                    data[j] = key + j;
                }
                live.Add((data, key));
                while (live.Sum(l => (long)l.Data.Length) > 4_000_000)
                {
                    live.RemoveAt(rng.Next(live.Count));
                }
                if (rng.OneIn(15))
                {
                    Heap.Some(rng);
                }
                var (old, oldKey) = live[rng.Next(live.Count)];
                Check.That(Intact(old, oldKey), $"a large array of {old.Length * 8L} bytes changed");
            }
            Check.That(live.All(l => Intact(l.Data, l.Key)), "a large array changed");
        });
    }

    /// <summary>Large arrays that are the only holders of small objects, and the other way round.</summary>
    private static void LargeReferences(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            const int length = 40_000;
            object[] chain = [0, "first"];
            for (int i = 1; i <= run.Scale(20); i++)
            {
                var next = new object[length + rng.Next(3 * length)];
                for (int j = 0; j < next.Length; j += 50)
                {
                    next[j] = i * 1000 + j;
                }
                next[^1] = new object[] { i, new Tuple<object>(chain) }; // small -> small -> large
                chain = next;
                Heap.Garbage(rng, 500);
                if (rng.OneIn(3))
                {
                    Heap.Some(rng);
                }
                if (i % 8 == 0)
                {
                    // Cuts the chain, so that memory stays bounded.
                    chain = [i, "first", new object[length]];
                    continue;
                }
                int expected = i;
                for (object at = chain; at is object[] array && array.Length > 3; expected--)
                {
                    for (int j = 0; j < array.Length - 1; j += 50)
                    {
                        if (array[j] is not int value || value != expected * 1000 + j)
                        {
                            Check.Fail($"element {j} of large array {expected} changed");
                        }
                    }
                    var link = (object[])array[^1];
                    Check.That(link[0] is int number && number == expected, $"the end of large array {expected} changed");
                    at = ((Tuple<object>)link[1]).Item1;
                }
            }
        });
    }

    /// <summary>Arrays that ask not to be zeroed are normal in every other way. Those with references are zeroed anyway.</summary>
    private static void Uninitialized(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var keep = new byte[100][];
            for (int i = run.Scale(3000); i > 0; i--)
            {
                int size = rng.OneIn(30) ? Edges[rng.Next(Edges.Length)] : rng.Next(10_000);
                var bytes = GC.AllocateUninitializedArray<byte>(size, pinned: rng.OneIn(4));
                Check.Equal(size, bytes.Length, "the length of an uninitialized array");
                CheckHeader(bytes);
                int slot = rng.Next(keep.Length);
                if (keep[slot] is { } old && old.AsSpan().ContainsAnyExcept((byte)slot))
                {
                    Check.Fail($"an uninitialized array of {old.Length} bytes was overwritten");
                }
                bytes.AsSpan().Fill((byte)slot);
                keep[slot] = bytes;
                if (rng.OneIn(5))
                {
                    var references = GC.AllocateUninitializedArray<object?>(size / 8);
                    Check.That(!references.AsSpan().ContainsAnyExcept((object?)null), "an array of references is not zeroed");
                }
                if (rng.OneIn(300))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    /// <summary>Allocates many times more than is alive. The process must not grow.</summary>
    private static void Reuse(Run run, int rounds, int count, int size)
    {
        var rng = run.Rng;
        var keep = new object?[Math.Max(10, count / 20)];
        Heap.Full();
        long before = Process.GetCurrentProcess().WorkingSet64, highest = 0, allocated = 0;
        for (int i = 0; i < rounds; i++)
        {
            for (int j = 0; j < count; j++)
            {
                var o = new byte[size + rng.Next(size)];
                for (int k = 0; k < o.Length; k += 4096)
                {
                    o[k] = 1; // memory that nobody writes to costs nothing
                }
                allocated += o.Length;
                if (rng.OneIn(20))
                {
                    keep[rng.Next(keep.Length)] = o;
                }
            }
            if (i % 50 == 0)
            {
                highest = Math.Max(highest, Process.GetCurrentProcess().WorkingSet64 - before);
            }
        }
        // .NET's own collector takes up to a few hundred MB before it collects at all, depending on the processor's caches.
        long limit = 700L << 20;
        Check.That(highest < limit, $"{allocated >> 20} MB of short-lived objects made the process {highest >> 20} MB larger");
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long live = GC.GetTotalMemory(false);
        Check.That(live < 200L << 20, $"after a full collection, {live >> 20} MB are in use");
    }

    /// <summary>Every tenth object survives. What is between them must be found again.</summary>
    private static void ReuseHoles(Run run)
    {
        var survivors = new List<byte[]>();
        long limit = 1100L << 20;
        long before = Process.GetCurrentProcess().WorkingSet64;
        for (int round = 0; round < run.Scale(30); round++)
        {
            if (round % 10 == 0)
            {
                survivors.Clear();
            }
            for (int i = 0; i < 400_000; i++)
            {
                var o = new byte[run.Rng.Next(300)];
                if (i % 10 == 0)
                {
                    survivors.Add(o);
                }
            }
            if (round % 3 == 0)
            {
                GC.Collect();
            }
        }
        long growth = Process.GetCurrentProcess().WorkingSet64 - before;
        Check.That(growth < limit, $"the process grew by {growth >> 20} MB for at most {30 * 4} MB of live objects");
    }

    /// <summary>
    /// An old heap with gaps, and objects of 1 KB that fit into them and die at once. A few small ones survive each time, so that there are always blocks
    /// that are almost empty. Collections that look only at new objects have to find the places of the dead again, too.
    /// </summary>
    private static void ReuseMediumGaps(Run run)
    {
        const int Rounds = 240, PerRound = 16_000, Survivors = 200; // not scaled: with ts-sharp's collector, the error costs 8 KB for each survivor
        var old = new byte[]?[200_000];
        for (int i = 0; i < old.Length; i++)
        {
            old[i] = new byte[100];
        }
        for (int i = 0; i < old.Length; i++)
        {
            if ((i & 63) >= 16)
            {
                old[i] = null;
            }
        }
        var few = new byte[Rounds * Survivors][];
        GC.Collect();
        long before = Environment.WorkingSet, highest = 0;
        for (int round = 0, kept = 0; round < Rounds; round++)
        {
            for (int i = 0; i < PerRound; i++)
            {
                Heap.Opaque(new byte[1000])[0] = 1;
                if (i % (PerRound / Survivors) == 0)
                {
                    few[kept++] = new byte[40];
                }
            }
            GC.Collect(0);
            highest = Math.Max(highest, Environment.WorkingSet - before);
        }
        GC.KeepAlive(old);
        GC.KeepAlive(few);
        Check.That(highest < 150L << 20, $"16 MB of short-lived objects at a time, with a collection of new objects after each, made the process {highest >> 20} MB larger");
    }

    /// <summary>
    /// ts-sharp's collector is told when a project of a build has ended, by GCCollectionMode.Optimized. It has to collect then if there is much garbage: also
    /// if hardly anything was allocated since the last collection, which found the whole project alive.
    /// </summary>
    private static void EndOfProject(Run run)
    {
        if (!GC.GetConfigurationVariables().ContainsKey("TsGcThreads"))
        {
            return; // Another collector may do what it likes.
        }
        for (int round = 0; round < 3; round++)
        {
            Garbage(50);
            End();
            object project = Project();
            GC.Collect();
            var remembered = new WeakReference(project);
            GC.KeepAlive(project);
            project = null!;
            Forget();
            End();
            Check.That(!remembered.IsAlive, "the memory of a project that has ended was not collected");
            int before = GC.CollectionCount(0);
            End();
            Check.Equal(before, GC.CollectionCount(0), "collections, when there was no garbage");
        }

        static void End() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Garbage(int megabytes)
        {
            for (int i = 0; i < megabytes * 1024; i++) Heap.Opaque(new byte[1000]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static object Project()
        {
            var parts = new byte[200 * 1024][];
            for (int i = 0; i < parts.Length; i++) parts[i] = new byte[1000];
            return parts;
        }

        // Overwrites what is left of the last calls on the stack.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Forget() => Heap.Opaque(new byte[10])[0] = 1;
    }

    [DllImport("libc")]
    private static extern unsafe int mlock(void* start, nuint size);

    [DllImport("libc")]
    private static extern unsafe int munlock(void* start, nuint size);

    /// <summary>Locked memory cannot be given back to the system. A new array in the same place must be zero all the same.</summary>
    private static void LockedPages(Run run)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        const int Size = 5 << 20;
        for (int round = run.Scale(10); round > 0; round--)
        {
            nint place = LockAndDrop(Size);
            if (place == 0)
            {
                Run.Note("the system does not let memory.locked-pages lock 5 MB");
                return;
            }
            try
            {
                GC.Collect();
                for (int i = 0; i < 4; i++)
                {
                    byte[] bytes = Heap.Opaque(new byte[Size]);
                    Check.That(bytes.AsSpan().IndexOfAnyExcept((byte)0) < 0, "a new large array in memory that was locked is not zero");
                    bytes.AsSpan().Fill(0xBB);
                }
            }
            finally
            {
                unsafe
                {
                    _ = munlock((void*)place, Size);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe nint LockAndDrop(int size)
    {
        byte[] bytes = GC.AllocateArray<byte>(size, pinned: true);
        bytes.AsSpan().Fill(0xAA);
        nint place = (nint)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(bytes));
        int result = mlock((void*)place, (nuint)size);
        GC.KeepAlive(bytes);
        return result == 0 ? place : 0;
    }

    private sealed class Kept(Kept? next, int size, int number)
    {
        public readonly Kept? Next = next;
        public readonly byte[] Bytes = new byte[size];
        public int Number = number;
    }

    /// <summary>
    /// All threads keep everything until there is no memory: each must get an OutOfMemoryException, and can work on once the objects are dropped. That needs a small
    /// limit for the address space (ulimit -v); scripts/test_gc.py --only limits sets one.
    /// </summary>
    private static void Exhausted(Run run)
    {
        const long Largest = 2L << 30;
        long limit = long.MaxValue;
        if (OperatingSystem.IsLinux())
        {
            string line = File.ReadLines("/proc/self/limits").First(l => l.StartsWith("Max address space", StringComparison.Ordinal));
            if (long.TryParse(line[17..].Trim().Split(' ')[0], out long bytes))
            {
                limit = bytes;
            }
        }
        // On Windows, tests/gcfaults/job.py is the one who limits, and says so.
        if (int.TryParse(Environment.GetEnvironmentVariable("GCSTRESS_MEMORY_MB"), out int megabytes))
        {
            limit = (long)megabytes << 20;
        }
        if (limit > Largest)
        {
            Run.Note("memory.exhausted does nothing without ulimit -v of 2 GB or less");
            return;
        }
        foreach (int size in (ReadOnlySpan<int>)[100, 3000, 100_000])
        {
            int threads = run.Threads, failed = 0;
            run.Parallel(threads, (_, _) =>
            {
                Check.That(Exhaust(size, threads, ref failed), $"objects of {size} bytes changed when there was no memory left");
                GC.Collect();
                // More than there is, so that the places of the dead must be used again.
                for (long done = 0; done < Largest / threads; done += size)
                {
                    byte[] bytes = Heap.Opaque(new byte[size]);
                    Check.That(bytes[0] == 0 && bytes[size - 1] == 0, "a new array is not zero after an OutOfMemoryException");
                    bytes[0] = bytes[size - 1] = 0xAA;
                }
            });
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Exhaust(int size, int threads, ref int failed)
    {
        Kept? last = null;
        try
        {
            for (int i = 0; ; i++)
            {
                last = new Kept(last, size, i);
                last.Bytes[0] = last.Bytes[size - 1] = (byte)i;
            }
        }
        catch (OutOfMemoryException)
        {
            Interlocked.Increment(ref failed);
        }
        // Until all have failed. Nothing here may need memory.
        while (Volatile.Read(ref failed) < threads)
        {
            Thread.Sleep(1);
        }
        for (; last != null; last = last.Next)
        {
            if (last.Bytes[0] != (byte)last.Number || last.Bytes[size - 1] != (byte)last.Number || (last.Next != null && last.Next.Number != last.Number - 1))
            {
                return false;
            }
        }
        return true;
    }

    private static void ReusePinned(Run run)
    {
        long before = Process.GetCurrentProcess().WorkingSet64;
        var keep = new byte[50][];
        for (int i = 0; i < run.Scale(20_000); i++)
        {
            var o = GC.AllocateArray<byte>(run.Rng.Next(100_000), pinned: true);
            o.AsSpan().Fill(1);
            keep[i % keep.Length] = o;
        }
        long growth = Process.GetCurrentProcess().WorkingSet64 - before;
        Check.That(growth < 700L << 20, $"1 GB of short-lived pinned arrays made the process {growth >> 20} MB larger");
    }

    private static unsafe void Strings(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var kept = new Dictionary<int, string>();
            for (int i = run.Scale(15_000); i > 0; i--)
            {
                int length = rng.OneIn(300) ? rng.Next(150_000) : rng.Next(200);
                int key = rng.Next(500);
                string text = rng.Next(4) switch
                {
                    0 => new string((char)('a' + key % 26), length),
                    1 => string.Create(length, key, static (span, k) => span.Fill((char)('a' + k % 26))),
                    2 => new StringBuilder().Append((char)('a' + key % 26), length / 2).Append((char)('a' + key % 26), length - length / 2).ToString(),
                    _ => string.Concat(new string((char)('a' + key % 26), length / 2), new string((char)('a' + key % 26), length - length / 2)),
                };
                Check.Equal(length, text.Length, "the length of a string");
                fixed (char* start = text)
                {
                    Check.That(start[length] == 0, $"a string of {length} characters does not end with 0");
                }
                if (kept.TryGetValue(key, out string? old) && old.AsSpan().ContainsAnyExcept((char)('a' + key % 26)))
                {
                    Check.Fail($"a string of {old.Length} characters changed");
                }
                kept[key] = text;
                if (rng.OneIn(1500))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    private enum Color : byte { Red = 1, Green = 2 }

    private static void Boxes(Run run)
    {
        var rng = run.Rng;
        var boxes = new object?[20_000];
        static object? Box(int i) => (i % 8) switch
        {
            0 => i,
            1 => (long)i << 33,
            2 => (byte)i,
            3 => (double)i,
            4 => (Color)(i % 3),
            5 => new WithReference { Number = i, Reference = i.ToString(), Other = ~i },
            6 => (int?)i,
            _ => (i, i.ToString()),
        };
        for (int i = 0; i < boxes.Length; i++)
        {
            boxes[i] = Box(i);
        }
        for (int round = run.Scale(5); round > 0; round--)
        {
            Heap.Garbage(rng, 5000);
            Heap.Some(rng);
            for (int i = 0; i < boxes.Length; i++)
            {
                bool same = boxes[i] is WithReference w ? w.Number == i && w.Reference is string s && s == i.ToString() && w.Other == ~i : Equals(boxes[i], Box(i));
                Check.That(same, $"box {i} changed to {boxes[i]}");
                if (rng.OneIn(4))
                {
                    boxes[i] = Box(i);
                }
            }
        }
    }

    /// <summary>More than there is: an exception, and a heap that still works.</summary>
    private static void TooLarge(Run run)
    {
        for (int i = 0; i < run.Scale(5); i++)
        {
            int refused = 0;
            var held = new List<object>();
            try
            {
                for (int j = 0; j < 200; j++)
                {
                    // 16 GB each, not touched. A collector may hand out address space, but not 3 TB of it.
                    held.Add(GC.AllocateUninitializedArray<long>(Array.MaxLength));
                }
            }
            catch (OutOfMemoryException)
            {
                refused++;
            }
            Check.That(refused == 1, "3 TB were allocated");
            held.Clear();
            GC.Collect();
            var small = new List<int[]>();
            for (int j = 0; j < 10_000; j++)
            {
                small.Add([j, j + 1]);
            }
            Heap.Full();
            Check.That(small.TrueForAll(a => a[1] == a[0] + 1), "an array changed after memory had run out");
        }
    }
}
